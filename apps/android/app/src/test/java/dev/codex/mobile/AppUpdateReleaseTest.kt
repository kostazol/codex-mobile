package dev.codex.mobile

import kotlinx.coroutines.runBlocking
import okhttp3.OkHttpClient
import okhttp3.Protocol
import okhttp3.Request
import okhttp3.Response
import okhttp3.ResponseBody.Companion.toResponseBody
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class AppUpdateReleaseTest {
    @get:Rule val folder = TemporaryFolder()
    private val token = "github_pat_fixture"
    private val apk = "synthetic APK fixture".toByteArray()
    private val digest = sha256(apk)
    private val checksum = "$digest  codex-mobile-0.11.100.apk\n".toByteArray()
    private val repositoryName = "fixture/codex-mobile"
    private val repo = "/repos/$repositoryName"
    private val publicAsset = "/$repositoryName/releases/download/v0.11.100-preview.1/codex-mobile-0.11.100.apk"

    @Test(timeout = 10_000) fun comparesNumericVersionsAndIgnoresDraftsAndBridgeOnlyReleases() = runBlocking {
        val client = client { request ->
            when (request.url.encodedPath) {
                repo -> privateRepository(request)
                "$repo/releases" -> {
                    assertEquals("Bearer $token", request.header("Authorization"))
                    response(request, """[
                    {"tag_name":"v0.11.122-preview.1","draft":true,"assets":[{"name":"codex-mobile-0.11.122.apk"}]},
                    {"tag_name":"v0.11.121-preview.1","draft":false,"assets":[{"name":"CodexMobileSetup.exe"}]},
                    ${release("0.11.100", 2)}, ${release("0.11.99", 1)}, ${release("0.11.100", 1)}
                    ]""".toByteArray())
                }
                else -> error("Unexpected API path")
            }
        }
        val update = client.latest(token, "0.11.87")
        assertEquals("v0.11.100-preview.2", update?.tag)
        assertEquals(100L, update?.apk?.id)
        assertNull(client.latest(token, "0.11.100"))
    }

    @Test(timeout = 10_000) fun checksBothPublishedDigestsAndKeepsGitHubTokenOffTheAssetHost() = runBlocking {
        val client = client { request ->
            when (request.url.host) {
                "api.github.com" -> {
                    if (request.url.encodedPath == repo) return@client privateRepository(request)
                    assertEquals("Bearer $token", request.header("Authorization"))
                    when (request.url.encodedPath) {
                        "$repo/releases" -> response(request, "[${release("0.11.100", 1)}]".toByteArray())
                        "$repo/releases/assets/101" -> response(request, checksum)
                        "$repo/releases/assets/100" -> response(request, byteArrayOf(), code = 302,
                            location = "https://release-assets.githubusercontent.com/update?test=1")
                        else -> error("Unexpected API path")
                    }
                }
                "release-assets.githubusercontent.com" -> {
                    assertNull(request.header("Authorization"))
                    response(request, apk)
                }
                else -> error("Unexpected host")
            }
        }
        val candidate = requireNotNull(client.latest(token, "0.11.87"))
        val file = folder.newFile()
        client.download(token, candidate, file)
        assertArrayEquals(apk, file.readBytes())
    }

    @Test(timeout = 10_000) fun discoversAndDownloadsPublicReleasesAnonymouslyEvenWithASavedToken() = runBlocking {
        val public = client(privateChannel = false) { request ->
            assertNull(request.header("Authorization"))
            when (request.url.host) {
                "api.github.com" -> when (request.url.encodedPath) {
                    repo -> response(request, repository(isPrivate = false).toByteArray())
                    "$repo/releases" -> response(request, "[${release("0.11.100", 1)}]".toByteArray())
                    else -> error("Unexpected public metadata path")
                }
                "github.com" -> when (request.url.encodedPath) {
                    "$publicAsset.sha256" -> response(request, checksum)
                    publicAsset -> response(request, byteArrayOf(), code = 302,
                        location = "https://release-assets.githubusercontent.com/update?test=1")
                    else -> error("Unexpected public asset path")
                }
                "release-assets.githubusercontent.com" -> response(request, apk)
                else -> error("Unexpected host")
            }
        }
        for (savedToken in listOf(null, token)) {
            val candidate = requireNotNull(public.latest(savedToken, "0.11.87"))
            assertFalse(candidate.privateRepository)
            val file = folder.newFile()
            public.download(savedToken, candidate, file)
            assertArrayEquals(apk, file.readBytes())
            if (savedToken != null) {
                public.download(savedToken, candidate.copy(privateRepository = true), file)
                assertArrayEquals(apk, file.readBytes())
            }
        }
    }

    @Test(timeout = 10_000) fun publicChannelNeverFallsBackToSavedTokenWhenEmptyOrUnavailable() = runBlocking {
        val empty = client(privateChannel = false) { request ->
            assertNull(request.header("Authorization"))
            when (request.url.encodedPath) {
                repo -> response(request, repository(isPrivate = false).toByteArray())
                "$repo/releases" -> response(request, "[]".toByteArray())
                else -> error("Unexpected public metadata path")
            }
        }
        assertNull(empty.latest(token, "0.11.87"))

        val unavailable = client(privateChannel = false) { request ->
            assertEquals(repo, request.url.encodedPath)
            assertNull(request.header("Authorization"))
            response(request, byteArrayOf(), code = 404)
        }
        assertFailure(AppUpdateProblem.ChannelUnavailable) { unavailable.latest(token, "0.11.87") }
    }

    @Test(timeout = 10_000) fun requestsCredentialsOnlyAfterTheExactAnonymousRepository404() = runBlocking {
        val lacksAccess = client { request ->
            assertEquals(repo, request.url.encodedPath)
            assertNull(request.header("Authorization"))
            response(request, byteArrayOf(), code = 404)
        }
        assertFailure(AppUpdateProblem.Credentials) { lacksAccess.latest(null, "0.11.87") }

        val rateLimited = client { request ->
            assertEquals(repo, request.url.encodedPath)
            assertNull(request.header("Authorization"))
            response(request, byteArrayOf(), code = 403).newBuilder().header("X-RateLimit-Remaining", "0").build()
        }
        assertFailure(AppUpdateProblem.Network) { rateLimited.latest(token, "0.11.87") }

        val wrongRepo = client { request ->
            assertEquals(repo, request.url.encodedPath)
            if (request.header("Authorization") == null) response(request, byteArrayOf(), code = 404)
            else response(request, repository("another/repository").toByteArray())
        }
        assertFailure { wrongRepo.latest(token, "0.11.87") }

        for (name in listOf("", "fixture/..", "https://example.invalid/repo")) {
            val disabled = client(name) { error("An invalid release channel was contacted") }
            assertFailure(AppUpdateProblem.ChannelUnavailable) { disabled.latest(token, "0.11.87") }
        }
    }

    @Test(timeout = 10_000) fun rejectsWrongChecksumAndUntrustedRedirect() = runBlocking {
        val candidate = AppUpdateRelease(
            "v0.11.100-preview.1", "0.11.100",
            AppUpdateAsset(100, apk.size.toLong(), "codex-mobile-0.11.100.apk", digest),
            AppUpdateAsset(101, checksum.size.toLong(), "codex-mobile-0.11.100.apk.sha256", sha256(checksum)),
            privateRepository = false,
        )
        val corrupted = checksum.copyOf().apply { this[0] = (this[0] + 1).toByte() }
        val wrongChecksum = client(privateChannel = false) { request -> response(request, corrupted) }
        assertFailure { wrongChecksum.download(token, candidate, folder.newFile()) }
        val untrusted = client(privateChannel = false) { request ->
            when (request.url.encodedPath) {
                "$publicAsset.sha256" -> response(request, checksum)
                publicAsset -> response(request, byteArrayOf(), code = 302,
                    location = "https://another.example.invalid/download")
                else -> error("Untrusted target was contacted")
            }
        }
        assertFailure { untrusted.download(token, candidate, folder.newFile()) }
    }

    private suspend fun assertFailure(problem: AppUpdateProblem = AppUpdateProblem.InvalidRelease, operation: suspend () -> Any?) {
        val failure = runCatching { operation() }.exceptionOrNull() as? AppUpdateException
        assertEquals(problem, failure?.problem)
    }

    private fun privateRepository(request: Request): Response {
        val authorization = request.header("Authorization") ?: return response(request, byteArrayOf(), code = 404)
        assertEquals("Bearer $token", authorization)
        return response(request, repository().toByteArray())
    }

    private fun repository(name: String = repositoryName, isPrivate: Boolean = true) = """{"full_name":"$name","private":$isPrivate}"""

    private fun release(version: String, preview: Int) = """{
        "tag_name":"v$version-preview.$preview","draft":false,"prerelease":true,"assets":[
          {"name":"codex-mobile-$version.apk","state":"uploaded","size":${apk.size},"id":100,"digest":"sha256:$digest"},
          {"name":"codex-mobile-$version.apk.sha256","state":"uploaded","size":${checksum.size},"id":101,"digest":"sha256:${sha256(checksum)}"}
        ]}"""

    private fun client(repository: String = repositoryName, privateChannel: Boolean = true, answer: (Request) -> Response) = GitHubAppUpdateReleases(
        OkHttpClient.Builder().followRedirects(false).addInterceptor { answer(it.request()) }.build(),
        configuredRepository = repository,
        privateChannel = privateChannel,
    )

    private fun response(request: Request, body: ByteArray, code: Int = 200, location: String? = null): Response =
        Response.Builder().request(request).protocol(Protocol.HTTP_1_1).code(code).message("Fixture")
            .body(body.toResponseBody()).apply { if (location != null) header("Location", location) }.build()
}
