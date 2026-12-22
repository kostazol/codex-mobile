package dev.codex.mobile

import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.serialization.SerialName
import kotlinx.serialization.Serializable
import kotlinx.serialization.SerializationException
import okhttp3.Call
import okhttp3.Callback
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import java.io.File
import java.io.IOException
import java.security.DigestOutputStream
import java.security.MessageDigest
import java.util.concurrent.TimeUnit
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException

internal enum class AppUpdateProblem { ChannelUnavailable, Credentials, Network, InvalidRelease, Install, Storage }

internal class AppUpdateException(val problem: AppUpdateProblem) : IOException(problem.name)

@Serializable
internal data class AppUpdateAsset(val id: Long, val size: Long, val name: String, val sha256: String?)
@Serializable
internal data class AppUpdateRelease(
    val tag: String,
    val version: String,
    val apk: AppUpdateAsset,
    val checksum: AppUpdateAsset,
    val privateRepository: Boolean,
)

internal interface AppUpdateReleases {
    val repository: String?
    val privateChannel: Boolean
    suspend fun latest(token: String?, currentVersion: String): AppUpdateRelease?
    suspend fun download(token: String?, release: AppUpdateRelease, destination: File)
}

private const val PAGE_SIZE = 30
private const val MAX_PAGES = 3
private const val MAX_APK = 128L * 1024 * 1024
private const val MAX_CHECKSUM = 256L
private const val GitHubJson = "application/vnd.github+json"
private const val BinaryContent = "application/octet-stream"
private val repositorySlug = Regex("[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?/[A-Za-z0-9._-]{1,100}")
private val releaseTag = Regex("""v([0-9]{1,5})\.([0-9]{1,5})\.([0-9]{1,5})(?:-preview\.([0-9]{1,5}))?""")
private val sha256Digest = Regex("sha256:([a-f0-9]{64})")
private val downloadHosts = setOf("release-assets.githubusercontent.com", "objects.githubusercontent.com")

private data class ReleaseVersion(val major: Int, val minor: Int, val patch: Int, val preview: Int) :
    Comparable<ReleaseVersion> {
    override fun compareTo(other: ReleaseVersion) =
        compareValuesBy(this, other, ReleaseVersion::major, ReleaseVersion::minor, ReleaseVersion::patch, ReleaseVersion::preview)
}

private fun versionOrder(tag: String): ReleaseVersion? {
    val parts = releaseTag.matchEntire(tag)?.groupValues ?: return null
    return ReleaseVersion(parts[1].toInt(), parts[2].toInt(), parts[3].toInt(), parts[4].toIntOrNull() ?: Int.MAX_VALUE)
}

internal fun AppUpdateRelease.validFor(installedVersion: String): Boolean {
    val installed = versionOrder("v$installedVersion") ?: return false
    val offered = versionOrder(tag) ?: return false
    val name = "codex-mobile-$version.apk"
    return offered > installed && version == tag.removePrefix("v").substringBefore("-") &&
        apk.id > 0 && apk.size in 1..MAX_APK && apk.name == name &&
        apk.sha256?.matches(Regex("[a-f0-9]{64}")) == true &&
        checksum.id > 0 && checksum.id != apk.id && checksum.size in 1..MAX_CHECKSUM && checksum.name == "$name.sha256"
}

@Serializable
private data class GitHubRepository(
    @SerialName("full_name") val fullName: String,
    @SerialName("private") val isPrivate: Boolean,
)

@Serializable
private data class GitHubRelease(
    @SerialName("tag_name") val tag: String = "",
    val draft: Boolean? = null,
    val assets: List<GitHubAsset> = emptyList(),
)

@Serializable
private data class GitHubAsset(
    val id: Long = 0,
    val name: String = "",
    val size: Long = 0,
    val state: String = "",
    val digest: String? = null,
)

private fun invalidRelease(): Nothing = throw AppUpdateException(AppUpdateProblem.InvalidRelease)
private fun credentialsRequired(): Nothing = throw AppUpdateException(AppUpdateProblem.Credentials)

private fun GitHubRelease.apkName() = "codex-mobile-${tag.substringAfter("v").substringBefore("-")}.apk"

private fun GitHubRelease.asset(name: String, limit: Long, digestRequired: Boolean): AppUpdateAsset {
    val asset = assets.singleOrNull { it.name == name } ?: invalidRelease()
    val digest = asset.digest?.let { sha256Digest.matchEntire(it)?.groupValues?.get(1) ?: invalidRelease() }
    if (asset.id <= 0 || asset.state != "uploaded" || asset.size !in 1..limit || digestRequired && digest == null) {
        invalidRelease()
    }
    return AppUpdateAsset(asset.id, asset.size, name, digest)
}

internal class GitHubAppUpdateReleases(
    private val http: OkHttpClient = OkHttpClient.Builder()
        .connectTimeout(8, TimeUnit.SECONDS)
        .readTimeout(20, TimeUnit.SECONDS)
        .callTimeout(120, TimeUnit.SECONDS)
        .followRedirects(false)
        .followSslRedirects(false)
        .build(),
    configuredRepository: String = BuildConfig.APP_UPDATE_REPOSITORY,
    override val privateChannel: Boolean = BuildConfig.APP_UPDATE_PRIVATE_CHANNEL,
) : AppUpdateReleases {
    override val repository = configuredRepository.takeIf {
        repositorySlug.matches(it) && it.substringAfter('/') !in setOf(".", "..")
    }

    private data class CachedApiResponse(val etag: String, val body: String)
    private val etagLock = Any()
    private val etagCache = LinkedHashMap<String, CachedApiResponse>(16, 0.75f, true)

    private fun repositoryName() = repository ?: throw AppUpdateException(AppUpdateProblem.ChannelUnavailable)

    override suspend fun latest(token: String?, currentVersion: String): AppUpdateRelease? {
        val name = repositoryName()
        val api = "https://api.github.com/repos/$name".toHttpUrl()
        val current = versionOrder("v$currentVersion") ?: invalidRelease()
        val visibility = readRepository(api, name, null) ?: if (privateChannel) {
            readRepository(api, name, token ?: credentialsRequired()) ?: invalidRelease()
        } else {
            throw AppUpdateException(AppUpdateProblem.ChannelUnavailable)
        }
        val releaseToken = if (visibility.isPrivate) token ?: credentialsRequired() else null
        var best: GitHubRelease? = null
        var bestOrder = current
        for (page in 1..MAX_PAGES) {
            val url = api.newBuilder().addPathSegment("releases").addQueryParameter("per_page", "$PAGE_SIZE")
                .addQueryParameter("page", "$page").build()
            val body = cachedApiText(url, releaseToken, 2L * 1024 * 1024) ?: invalidRelease()
            val releases = try {
                WireJson.decodeFromString<List<GitHubRelease>>(body)
            } catch (_: SerializationException) {
                invalidRelease()
            }
            if (releases.size > PAGE_SIZE) invalidRelease()
            for (release in releases) {
                if (release.draft != false) continue
                val order = versionOrder(release.tag) ?: continue
                if (order <= bestOrder || release.assets.none { it.name == release.apkName() }) continue
                best = release
                bestOrder = order
            }
            if (releases.size < PAGE_SIZE) break
        }
        val release = best ?: return null
        val assetName = release.apkName()
        return AppUpdateRelease(release.tag, release.tag.substringAfter("v").substringBefore("-"),
            release.asset(assetName, MAX_APK, digestRequired = true),
            release.asset("$assetName.sha256", MAX_CHECKSUM, digestRequired = false),
            privateRepository = visibility.isPrivate)
    }

    override suspend fun download(token: String?, release: AppUpdateRelease, destination: File) {
        val name = repositoryName()
        val api = "https://api.github.com/repos/$name".toHttpUrl()
        // Check visibility again before using a token saved for a previously private channel.
        val releaseToken = if (privateChannel && release.privateRepository && readRepository(api, name, null) == null) {
            token ?: credentialsRequired()
        } else null
        val assetRoot = if (releaseToken == null) "https://github.com/$name/releases/download".toHttpUrl() else api
        val checksum = asset(assetRoot, releaseToken, release.tag, release.checksum) { response ->
            response.text(release.checksum.size).also {
                if (it.toByteArray(Charsets.UTF_8).size.toLong() != release.checksum.size) invalidRelease()
                val digest = release.checksum.sha256
                if (digest != null && sha256(it.toByteArray(Charsets.UTF_8)) != digest) invalidRelease()
            }
        }
        if (checksum != "${release.apk.sha256}  ${release.apk.name}\n") invalidRelease()
        asset(assetRoot, releaseToken, release.tag, release.apk) { response ->
            val body = response.body ?: invalidRelease()
            val length = body.contentLength()
            if (length >= 0 && length != release.apk.size) invalidRelease()
            val digest = MessageDigest.getInstance("SHA-256")
            var received = 0L
            val source = body.byteStream()
            DigestOutputStream(destination.outputStream(), digest).use { output ->
                val buffer = ByteArray(32 * 1024)
                while (true) {
                    val count = source.read(buffer)
                    if (count < 0) break
                    received += count
                    if (received > release.apk.size) invalidRelease()
                    output.write(buffer, 0, count)
                }
            }
            if (received != release.apk.size || digest.digest().toHexString() != release.apk.sha256) invalidRelease()
        }
    }

    private suspend fun readRepository(api: HttpUrl, name: String, token: String?): GitHubRepository? {
        val body = cachedApiText(api, token, 64L * 1024, allowNotFound = token == null) ?: return null
        val result = try {
            WireJson.decodeFromString<GitHubRepository>(body)
        } catch (_: SerializationException) {
            invalidRelease()
        }
        if (!result.fullName.equals(name, ignoreCase = true) || (token == null && result.isPrivate)) invalidRelease()
        return result
    }

    private suspend fun cachedApiText(url: HttpUrl, token: String?, limit: Long, allowNotFound: Boolean = false): String? {
        val key = "${token != null}:$url"
        val cached = synchronized(etagLock) { etagCache[key] }
        return exchange(apiRequest(url, token, GitHubJson, cached?.etag)) { response ->
            if (allowNotFound && response.code == 404) {
                synchronized(etagLock) { etagCache.remove(key) }
                return@exchange null
            }
            if (response.code == 304 && cached != null) return@exchange cached.body
            requireSuccess(response, authenticated = token != null)
            val text = response.text(limit)
            val etag = response.header("ETag")?.trim()?.takeIf { it.isNotEmpty() && it.length <= 256 }
            synchronized(etagLock) {
                if (etag != null) {
                    etagCache[key] = CachedApiResponse(etag, text)
                    if (etagCache.size > 16) etagCache.remove(etagCache.keys.first())
                } else {
                    etagCache.remove(key)
                }
            }
            text
        }
    }

    private fun apiRequest(url: HttpUrl, token: String?, accept: String, etag: String? = null) = Request.Builder().url(url)
        .header("Accept", accept).apply {
            if (token != null) header("Authorization", "Bearer $token")
            if (etag != null) header("If-None-Match", etag)
        }
        .header("X-GitHub-Api-Version", "2022-11-28").build()

    private suspend fun <T> asset(root: HttpUrl, token: String?, tag: String, asset: AppUpdateAsset, read: (Response) -> T): T {
        val request = if (token == null) {
            val url = root.newBuilder().addPathSegment(tag).addPathSegment(asset.name).build()
            Request.Builder().url(url).header("Accept", BinaryContent).build()
        } else {
            val url = root.newBuilder().addPathSegments("releases/assets/${asset.id}").build()
            apiRequest(url, token, BinaryContent)
        }
        val result = exchange(request) { response ->
            if (response.code == 302) {
                val target = response.header("Location")?.toHttpUrlOrNull()?.takeIf {
                    it.isHttps && it.port == 443 && it.host in downloadHosts && it.username.isEmpty() &&
                        it.password.isEmpty() && it.fragment == null
                } ?: invalidRelease()
                AssetResponse.Redirect(target)
            } else {
                requireSuccess(response, authenticated = token != null)
                AssetResponse.Bytes(read(response))
            }
        }
        return when (result) {
            is AssetResponse.Bytes -> result.value
            is AssetResponse.Redirect -> exchange(Request.Builder().url(result.url).build()) { response ->
                requireSuccess(response)
                read(response)
            }
        }
    }

    private sealed interface AssetResponse<out T> {
        data class Bytes<T>(val value: T) : AssetResponse<T>
        data class Redirect(val url: HttpUrl) : AssetResponse<Nothing>
    }

    private fun requireSuccess(response: Response, authenticated: Boolean = false) {
        if (response.code == 200) return
        val limited = response.header("X-RateLimit-Remaining") == "0" || response.header("Retry-After") != null
        val credentials = authenticated && (response.code == 401 || response.code == 404 || response.code == 403 && !limited)
        throw AppUpdateException(if (credentials) AppUpdateProblem.Credentials else AppUpdateProblem.Network)
    }

    private fun Response.text(maximum: Long): String {
        val source = body?.source() ?: invalidRelease()
        if (source.request(maximum + 1)) invalidRelease()
        return source.readUtf8()
    }

    private suspend fun <T> exchange(request: Request, read: (Response) -> T): T =
        suspendCancellableCoroutine { continuation ->
            val call = http.newCall(request)
            continuation.invokeOnCancellation { call.cancel() }
            call.enqueue(object : Callback {
                override fun onFailure(call: Call, e: IOException) {
                    if (continuation.isActive) continuation.resumeWithException(AppUpdateException(AppUpdateProblem.Network))
                }

                override fun onResponse(call: Call, response: Response) {
                    try {
                        val result = response.use(read)
                        if (continuation.isActive) continuation.resume(result)
                    } catch (error: Exception) {
                        if (continuation.isActive) continuation.resumeWithException(error)
                    }
                }
            })
        }
}

internal fun sha256(bytes: ByteArray): String = MessageDigest.getInstance("SHA-256").digest(bytes).toHexString()

private fun ByteArray.toHexString(): String = joinToString("") { "%02x".format(it) }
