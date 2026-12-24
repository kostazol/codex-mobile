package dev.codex.mobile

import android.content.Intent
import kotlinx.coroutines.flow.Flow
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
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File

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

    @Test(timeout = 10_000) fun promotesStableTagsWithoutOfferingTheInstalledApkAgain() = runBlocking {
        val stableVersion = "0.11.122"
        val stableAsset = "/$repositoryName/releases/download/v$stableVersion/codex-mobile-$stableVersion.apk"
        val stableChecksum = "$digest  codex-mobile-$stableVersion.apk\n".toByteArray()
        var catalog = "[${release(stableVersion, 2)}, ${release(stableVersion)}, ${release("0.11.121", 1)}]"
        val public = client(privateChannel = false) { request ->
            assertNull(request.header("Authorization"))
            when (request.url.host) {
                "api.github.com" -> when (request.url.encodedPath) {
                    repo -> response(request, repository(isPrivate = false).toByteArray())
                    "$repo/releases" -> response(request, catalog.toByteArray())
                    else -> error("Unexpected public metadata path")
                }
                "github.com" -> when (request.url.encodedPath) {
                    "$stableAsset.sha256" -> response(request, stableChecksum)
                    stableAsset -> response(request, apk)
                    else -> error("Unexpected stable release asset path")
                }
                else -> error("Unexpected host")
            }
        }
        val stable = requireNotNull(public.latest(token, "0.11.121"))
        assertEquals("v$stableVersion", stable.tag)
        assertEquals(stableVersion, stable.version)
        assertTrue(stable.validFor("0.11.121"))
        assertFalse(stable.validFor(stableVersion))
        val file = folder.newFile()
        public.download(token, stable, file)
        assertArrayEquals(apk, file.readBytes())
        assertNull(public.latest(token, stableVersion))

        catalog = "[${release("0.11.123", 1)}, ${release("0.11.123")}, ${release(stableVersion)}]"
        assertEquals("v0.11.123", public.latest(token, stableVersion)?.tag)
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

    @Test fun existingUpdatePreferencesEnablePreloadWithoutChangingTokenOrAutomaticChecks() {
        val existing = WireJson.decodeFromString<AppUpdatePreferences>("""{"token":"$token","automatic":false}""")
        assertEquals(token, existing.token)
        assertFalse(existing.automatic)
        assertTrue(existing.preload)
        assertTrue(WireJson.decodeFromString<AppUpdatePreferences>("{}").preload)
        val disabled = existing.copy(preload = false)
        assertEquals(disabled, WireJson.decodeFromString<AppUpdatePreferences>(WireJson.encodeToString(disabled)))
    }

    @Test(timeout = 10_000) fun verifiedPreloadSurvivesRestartAndReusesBytesWithoutAnotherDownload() = runBlocking {
        val source = PreloadFixture()
        val candidate = preloadRelease()
        val file = source.cache().prepare(candidate, token)
        assertArrayEquals(apk, file.readBytes())
        assertFalse(source.metadata.readText().contains(token))
        assertTrue(source.verified.contains(candidate))

        val restored = source.cache()
        source.verified.clear()
        assertEquals(candidate, restored.restore())
        assertTrue(source.verified.contains(candidate))
        assertArrayEquals(apk, restored.prepare(candidate, token).readBytes())
        assertEquals(listOf(candidate), source.downloads)

        restored.clear()
        assertFalse(file.exists())
        assertFalse(source.metadata.exists())
        assertNull(source.cache().restore())
    }

    @Test(timeout = 10_000) fun replacingAnAssetUnderTheSameTagRequiresANewDownload() = runBlocking {
        val source = PreloadFixture()
        val first = preloadRelease()
        source.cache().prepare(first, token)
        val republished = first.copy(apk = first.apk.copy(id = 200))
        source.cache().prepare(republished, token)
        assertEquals(republished, source.cache().restore())

        source.payload = modifiedApk()
        val replacement = preloadRelease(source.payload, id = 300)
        assertEquals(first.tag, replacement.tag)
        assertArrayEquals(source.payload, source.cache().prepare(replacement, token).readBytes())
        assertEquals(replacement, source.cache().restore())
        assertEquals(listOf(first, republished, replacement), source.downloads)
    }

    @Test(timeout = 10_000) fun tamperedOrTruncatedPreloadsAreRemoved() = runBlocking {
        val source = PreloadFixture()
        val candidate = preloadRelease()
        for (invalid in listOf(modifiedApk(), apk.copyOf(apk.size - 1))) {
            val file = source.cache().prepare(candidate, token)
            file.writeBytes(invalid)
            source.assertDiscarded(file)
        }
        assertEquals(2, source.downloads.size)
    }

    @Test(timeout = 10_000) fun corruptDownloadsAndWrongSignersNeverBecomeReady() = runBlocking {
        val source = PreloadFixture()
        val candidate = preloadRelease()
        for (invalid in listOf(modifiedApk(), apk.copyOf(apk.size - 1))) {
            source.payload = invalid
            assertFailure { source.cache().prepare(candidate, token) }
            assertNull(source.cache().restore())
        }
        source.payload = apk
        source.trusted = false
        assertFailure { source.cache().prepare(candidate, token) }
        assertFalse(source.metadata.exists())

        source.trusted = true
        val file = source.cache().prepare(candidate, token)
        source.trusted = false
        source.assertDiscarded(file)
    }

    @Test(timeout = 10_000) fun partialMalformedAndStalePreloadsAreDiscarded() = runBlocking {
        val source = PreloadFixture()
        val candidate = preloadRelease()
        val orphan = source.cache().prepare(candidate, token)
        assertTrue(source.metadata.delete())
        source.assertDiscarded(orphan)
        val missing = source.cache().prepare(candidate, token)
        assertTrue(missing.delete())
        source.assertDiscarded(missing)
        val broken = source.cache().prepare(candidate, token)
        source.metadata.writeText("""{"version":""")
        source.assertDiscarded(broken)
        val mismatched = source.cache().prepare(candidate, token)
        source.metadata.writeText(source.metadata.readText().replace(candidate.tag, "v0.11.101-preview.1"))
        source.assertDiscarded(mismatched)
        val partials = listOf("pending-download.apk", "pending-receipt.part").map { name ->
            source.metadata.resolveSibling(name).apply { writeBytes(apk) }
        }
        assertNull(source.cache().restore())
        partials.forEach { assertFalse(it.exists()) }
        for (installed in listOf(candidate.version, "0.11.101")) {
            val stale = source.cache().prepare(candidate, token)
            source.assertDiscarded(stale, installed)
        }
    }

    @Test(timeout = 10_000) fun preloadsCannotCrossRepositories() = runBlocking {
        val directory = folder.newFolder()
        val first = PreloadFixture(directory)
        val candidate = preloadRelease()
        first.cache().prepare(candidate, token)
        val other = PreloadFixture(directory, repository = "another/codex-mobile")
        assertNull(other.cache().restore())
        assertArrayEquals(apk, other.cache().prepare(candidate, token).readBytes())
        assertEquals(listOf(candidate), other.downloads)
        assertEquals(candidate, other.cache().restore())
        val public = PreloadFixture(directory, repository = other.repository, privateChannel = false)
        assertNull(public.cache().restore())
        assertFailure { public.cache().prepare(candidate, null) }
        assertTrue(public.downloads.isEmpty())
    }

    @Test(timeout = 10_000) fun backgroundPreloadRequiresBothPreferencesAndPrivateReleaseAccess() = runBlocking {
        val source = PreloadFixture()
        val enabled = AppUpdatePreferences(token = token)
        val candidate = preloadRelease()
        var checks = 0
        source.catalog = { checks++; candidate }
        for (settings in listOf(enabled.copy(automatic = false), enabled.copy(preload = false), enabled.copy(token = null))) {
            preloadAppUpdate(settings, source, source.cache(), "0.11.87")
        }
        assertEquals(0, checks)
        assertTrue(source.downloads.isEmpty())
        assertNull(source.cache().restore())

        repeat(2) { preloadAppUpdate(enabled, source, source.cache(), "0.11.87") }
        assertEquals(2, checks)
        assertEquals(listOf(candidate), source.downloads)
        assertEquals(candidate, source.cache().restore())
    }

    @Test(timeout = 10_000) fun offlinePreloadKeepsReadyBytesButWithdrawalAndRejectedCredentialsClearThem() = runBlocking {
        val source = PreloadFixture()
        val enabled = AppUpdatePreferences(token = token)
        val candidate = preloadRelease()
        val file = source.cache().prepare(candidate, token)
        suspend fun refresh() = preloadAppUpdate(enabled, source, source.cache(), "0.11.87")

        source.catalog = { throw AppUpdateException(AppUpdateProblem.Network) }
        assertFailure(AppUpdateProblem.Network) { refresh() }
        assertEquals(candidate, source.cache().restore())
        assertArrayEquals(apk, file.readBytes())

        source.catalog = { null }
        refresh()
        assertFalse(file.exists())
        assertFalse(source.metadata.exists())
        source.assertDiscarded(file)

        source.catalog = { candidate }
        refresh()
        assertEquals(candidate, source.cache().restore())
        source.catalog = { throw AppUpdateException(AppUpdateProblem.Credentials) }
        assertFailure(AppUpdateProblem.Credentials) { refresh() }
        assertFalse(file.exists())
        assertFalse(source.metadata.exists())
        source.assertDiscarded(file)
        assertEquals(listOf(candidate, candidate), source.downloads)
    }

    private fun modifiedApk() = apk.copyOf().apply { this[0] = (this[0] + 1).toByte() }

    private fun preloadRelease(bytes: ByteArray = apk, id: Long = 100): AppUpdateRelease {
        val name = "codex-mobile-0.11.100.apk"
        val hash = sha256(bytes)
        val manifest = "$hash  $name\n".toByteArray()
        return AppUpdateRelease(
            "v0.11.100-preview.1", "0.11.100",
            AppUpdateAsset(id, bytes.size.toLong(), name, hash),
            AppUpdateAsset(id + 1, manifest.size.toLong(), "$name.sha256", sha256(manifest)),
            privateRepository = true,
        )
    }

    private inner class PreloadFixture(
        private val directory: File = folder.newFolder(),
        override val repository: String = repositoryName,
        override val privateChannel: Boolean = true,
    ) : AppUpdateReleases, AppUpdateInstallation {
        val metadata get() = directory.resolve("release.json")
        val downloads = mutableListOf<AppUpdateRelease>()
        val verified = mutableListOf<AppUpdateRelease>()
        var payload = apk
        var trusted = true
        var catalog: (() -> AppUpdateRelease?)? = null

        fun cache(installed: String = "0.11.87") = AppUpdateCache(directory, this, this, installed)

        suspend fun assertDiscarded(file: File, installed: String = "0.11.87") {
            assertNull(cache(installed).restore())
            assertFalse(file.exists())
            assertFalse(metadata.exists())
        }

        override suspend fun latest(token: String?, currentVersion: String): AppUpdateRelease? {
            val check = checkNotNull(catalog) { "Cache operations must not query the release catalog" }
            assertEquals(this@AppUpdateReleaseTest.token, token)
            assertEquals("0.11.87", currentVersion)
            return check()
        }

        override suspend fun download(token: String?, release: AppUpdateRelease, destination: File) {
            assertEquals(this@AppUpdateReleaseTest.token, token)
            downloads.add(release)
            destination.writeBytes(payload)
        }

        override suspend fun verify(file: File, release: AppUpdateRelease) {
            assertTrue(file.isFile)
            verified.add(release)
            if (!trusted) throw AppUpdateException(AppUpdateProblem.InvalidRelease)
        }

        override fun permissionGranted(): Boolean = error("Preloading must not ask for install permission")
        override fun permissionSettings(): Intent = error("Preloading must not open Android settings")
        override fun install(file: File, release: AppUpdateRelease): Flow<AppUpdateInstallEvent> =
            error("Preloading must not start installation")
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

    private fun release(version: String, preview: Int? = null): String {
        val tag = if (preview == null) "v$version" else "v$version-preview.$preview"
        val releaseChecksum = "$digest  codex-mobile-$version.apk\n".toByteArray()
        return """{
        "tag_name":"$tag","draft":false,"prerelease":${preview != null},"assets":[
          {"name":"codex-mobile-$version.apk","state":"uploaded","size":${apk.size},"id":100,"digest":"sha256:$digest"},
          {"name":"codex-mobile-$version.apk.sha256","state":"uploaded","size":${releaseChecksum.size},"id":101,"digest":"sha256:${sha256(releaseChecksum)}"}
        ]}"""
    }

    private fun client(repository: String = repositoryName, privateChannel: Boolean = true, answer: (Request) -> Response) = GitHubAppUpdateReleases(
        OkHttpClient.Builder().followRedirects(false).addInterceptor { answer(it.request()) }.build(),
        configuredRepository = repository,
        privateChannel = privateChannel,
    )

    @Test(timeout = 10_000) fun reusesCachedPublicMetadataOnNotModifiedEtag() = runBlocking {
        var repoCalls = 0
        var releaseCalls = 0
        val public = client(privateChannel = false) { request ->
            when (request.url.encodedPath) {
                repo -> {
                    repoCalls++
                    if (repoCalls == 1) {
                        assertNull(request.header("If-None-Match"))
                        response(request, repository(isPrivate = false).toByteArray(), etag = "\"repo-v1\"")
                    } else {
                        assertEquals("\"repo-v1\"", request.header("If-None-Match"))
                        response(request, byteArrayOf(), code = 304)
                    }
                }
                "$repo/releases" -> {
                    releaseCalls++
                    if (releaseCalls == 1) {
                        assertNull(request.header("If-None-Match"))
                        response(request, "[${release("0.11.100", 1)}]".toByteArray(), etag = "\"rel-v1\"")
                    } else {
                        assertEquals("\"rel-v1\"", request.header("If-None-Match"))
                        response(request, byteArrayOf(), code = 304)
                    }
                }
                else -> error("Unexpected API path")
            }
        }
        val first = requireNotNull(public.latest(null, "0.11.87"))
        val second = requireNotNull(public.latest(null, "0.11.87"))
        assertEquals(first.tag, second.tag)
        assertEquals(2, repoCalls)
        assertEquals(2, releaseCalls)
    }

    private fun response(request: Request, body: ByteArray, code: Int = 200, location: String? = null, etag: String? = null): Response =
        Response.Builder().request(request).protocol(Protocol.HTTP_1_1).code(code).message("Fixture")
            .body(body.toResponseBody()).apply {
                if (location != null) header("Location", location)
                if (etag != null) header("ETag", etag)
            }.build()
}
