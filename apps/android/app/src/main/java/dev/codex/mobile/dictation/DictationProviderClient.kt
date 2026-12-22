package dev.codex.mobile

import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.serialization.SerializationException
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import okhttp3.Call
import okhttp3.Callback
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.MultipartBody
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import okio.BufferedSink
import java.io.IOException
import java.security.cert.CertificateException
import java.security.cert.CertPathValidatorException
import java.util.concurrent.TimeUnit
import javax.net.ssl.SSLPeerUnverifiedException
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException

internal enum class DictationProviderFailureKind { Credentials, Endpoint, RateLimited, Unavailable, Network, InvalidResponse, Rejected }

internal class DictationProviderFailure(val kind: DictationProviderFailureKind, val retryable: Boolean = false) :
    Exception("Dictation provider failed: ${kind.name}.")

internal class DictationProviderClient(private val allowLoopbackHttp: Boolean = BuildConfig.ALLOW_LOOPBACK_HTTP) {
    private val client = OkHttpClient.Builder()
        .connectTimeout(8, TimeUnit.SECONDS)
        .writeTimeout(60, TimeUnit.SECONDS)
        .readTimeout(120, TimeUnit.SECONDS)
        .callTimeout(120, TimeUnit.SECONDS)
        .retryOnConnectionFailure(false)
        .followRedirects(false)
        .followSslRedirects(false)
        .build()

    suspend fun transcribe(settings: DictationProviderSettings, operationId: String, wav: ByteArray): DictationResult {
        require(wav.size in (DICTATION_MIN_PCM_BYTES + 44)..(DICTATION_MAX_PCM_BYTES + 44))
        val destination = validateDictationProviderSettings(settings.endpoint, settings.model, settings.apiKey, allowLoopbackHttp)
        val multipart = MultipartBody.Builder().setType(MultipartBody.FORM)
            .addFormDataPart("file", "dictation.wav", wav.toRequestBody("audio/wav".toMediaType()))
            .addFormDataPart("model", destination.model)
            .addFormDataPart("response_format", "json")
            .build()
        val request = Request.Builder().url(destination.endpoint).header("Accept", "application/json")
            .apply { destination.apiKey?.let { header("Authorization", "Bearer $it") } }
            .post(object : RequestBody() {
                override fun contentType() = multipart.contentType()
                override fun contentLength() = multipart.contentLength()
                override fun writeTo(sink: BufferedSink) = multipart.writeTo(sink)
                // A transport replay could upload the same audio twice and consume quota.
                override fun isOneShot() = true
            }).build()
        val call = client.newCall(request)
        return suspendCancellableCoroutine { continuation ->
            continuation.invokeOnCancellation { call.cancel() }
            call.enqueue(object : Callback {
                override fun onFailure(call: Call, e: IOException) {
                    if (continuation.isActive) continuation.resumeWithException(networkFailure(e))
                }

                override fun onResponse(call: Call, response: Response) {
                    try {
                        val text = response.use(::readTranscript)
                        if (continuation.isActive) continuation.resume(DictationResult(operationId, text))
                    } catch (error: IOException) {
                        if (continuation.isActive) continuation.resumeWithException(networkFailure(error))
                    } catch (error: DictationProviderFailure) {
                        if (continuation.isActive) continuation.resumeWithException(error)
                    }
                }
            })
        }
    }

    private fun readTranscript(response: Response): String {
        if (!response.isSuccessful) throw when (response.code) {
            401 -> DictationProviderFailure(DictationProviderFailureKind.Credentials)
            in 300..399, 404, 405 -> DictationProviderFailure(DictationProviderFailureKind.Endpoint)
            408 -> DictationProviderFailure(DictationProviderFailureKind.Network, retryable = true)
            429 -> DictationProviderFailure(DictationProviderFailureKind.RateLimited, retryable = true)
            in 500..599 -> DictationProviderFailure(DictationProviderFailureKind.Unavailable, retryable = true)
            else -> DictationProviderFailure(DictationProviderFailureKind.Rejected)
        }
        fun invalidResponse(): Nothing = throw DictationProviderFailure(DictationProviderFailureKind.InvalidResponse)

        val source = response.body?.source() ?: invalidResponse()
        if (source.request(128L * 1024 + 1)) invalidResponse()
        val payload = try {
            WireJson.parseToJsonElement(source.readUtf8()) as? JsonObject
        } catch (_: SerializationException) {
            invalidResponse()
        }
        val text = (payload?.get("text") as? JsonPrimitive)?.takeIf { it.isString }?.content ?: invalidResponse()
        if (text.toByteArray(Charsets.UTF_8).size > 16 * 1024) invalidResponse()
        return text
    }

    private fun networkFailure(error: IOException): DictationProviderFailure {
        val certificate = error is SSLPeerUnverifiedException || generateSequence<Throwable>(error) { it.cause }.take(12).any {
            it is CertificateException || it is CertPathValidatorException
        }
        return DictationProviderFailure(DictationProviderFailureKind.Network, retryable = !certificate)
    }
}
