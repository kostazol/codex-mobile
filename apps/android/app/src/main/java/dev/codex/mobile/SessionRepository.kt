package dev.codex.mobile

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.security.MessageDigest
import java.util.UUID
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

/** Feature coordinators receive only the captured owner's authenticated API. */
internal interface AuthorizedSession {
    suspend fun <T> authorized(block: suspend MobileApi.(String) -> T): T
    fun captureOwner(): () -> Unit = {}
}

internal fun serverAddressProof(address: String, session: Session, challenge: String): String {
    val key = MessageDigest.getInstance("SHA-256").digest(session.refreshToken.toByteArray(Charsets.UTF_8))
    val message = listOf("codex-mobile/address-proof/v1", address, session.serverId, session.accountEpoch,
        session.deviceId, challenge).joinToString("\n")
    val mac = Mac.getInstance("HmacSHA256")
    mac.init(SecretKeySpec(key, "HmacSHA256"))
    return mac.doFinal(message.toByteArray(Charsets.UTF_8)).joinToString("") { "%02x".format(it) }
}

internal class SessionRepository(
    private val factory: (String) -> MobileApi,
    private val persistence: SessionPersistence,
    private val now: () -> Long
) : AuthorizedSession {
    private data class Connection(val origin: String, val address: String, val identity: Session, val api: MobileApi,
        val refreshGate: Mutex = Mutex(), var settlement: Session? = null)
    private data class PairCandidate(val api: MobileApi, val session: Session)
    private data class PairAttempt(val key: String, val operationId: String, var candidate: PairCandidate? = null)
    private val profileConnections = mutableMapOf<String, Connection>()
    private var connection: Connection? = null
    private var generation = 0L
    private var pairAttempt: PairAttempt? = null
    private var pairJob: Job? = null
    private var changingConnection = false
    var changed: (Session) -> Unit = {}

    fun restore() {
        val stored = persistence.credentials
        generation++
        profileConnections.clear()
        connection = profileConnection(stored)
    }

    fun invalidate() {
        connection?.let { profileConnections.remove(it.origin) }
        generation++; connection = null
        pairJob?.cancel(); pairJob = null; pairAttempt = null
    }

    fun cancelPair() { if (pairJob?.isActive != true) pairAttempt = null }

    fun detachForLogout(): suspend () -> Unit {
        val prior = connection; val token = persistence.credentials.session?.accessToken
        invalidate()
        return { if (prior != null && token != null) prior.api.logout(token) }
    }

    private fun verifyGeneration(expected: Long) { if (generation != expected) throw CancellationException("Session changed.") }

    private fun Session?.matchesPairing(identity: Session): Boolean = this != null &&
        serverId == identity.serverId && accountEpoch == identity.accountEpoch && deviceId == identity.deviceId

    private fun storedConnection(origin: String): StoredSession? =
        persistence.credentials.takeIf { it.origin == origin && it.session != null } ?: persistence.savedConnection(origin)

    private fun profileConnection(stored: StoredSession): Connection? {
        val session = stored.session ?: return null
        return profileConnections[stored.origin]?.takeIf { it.address == stored.address && session.matchesPairing(it.identity) }
            ?: Connection(stored.origin, stored.address, session, factory(stored.address)).also { profileConnections[stored.origin] = it }
    }

    private fun profileBound(owner: Connection): StoredSession {
        val stored = storedConnection(owner.origin)
        if (profileConnections[owner.origin] !== owner || stored == null || stored.address != owner.address ||
            !stored.session.matchesPairing(owner.identity)) {
            throw CancellationException("Session changed.")
        }
        return stored
    }

    private fun bound(owner: Connection, expected: Long): StoredSession {
        verifyGeneration(expected)
        if (changingConnection || connection !== owner) throw CancellationException("Session changed.")
        return profileBound(owner)
    }

    override fun captureOwner(): () -> Unit {
        val owner = connection
        val expected = generation
        return { bound(owner ?: throw CancellationException("Session changed."), expected) }
    }

    private suspend fun active(read: () -> StoredSession): StoredSession {
        currentCoroutineContext().ensureActive()
        return read()
    }

    private suspend fun verifyRequest(read: () -> StoredSession, verify: suspend (StoredSession) -> Unit) {
        verify(active(read))
        // The request check can suspend off Main. A different session may have taken over.
        active(read)
    }

    suspend fun computerReachability(origin: String): ComputerReachability {
        val owner = storedConnection(origin)?.let(::profileConnection) ?: return ComputerReachability.Unverified
        active { profileBound(owner) }
        val result = owner.api.computerReachability()
        active { profileBound(owner) }
        return result
    }

    fun pair(server: String, secret: String, scope: CoroutineScope, pairing: (Boolean, String?) -> Unit,
        beforeCommit: () -> Unit = {}, paired: (Session) -> Unit) {
        if (pairJob?.isActive == true) return
        val origin = server.trim().trimEnd('/')
        val attempt = pairingAttempt(origin, secret)
        val expected = generation
        pairing(true, null)
        pairJob = scope.launch(start = CoroutineStart.LAZY) {
            try {
                val candidate = attempt.candidate ?: run {
                    val client = factory(origin); val result = client.pair(secret, attempt.operationId)
                    currentCoroutineContext().ensureActive(); verifyGeneration(expected)
                    require(result.apiVersion == 1)
                    PairCandidate(client, result).also { attempt.candidate = it }
                }
                activate(expected, Connection(origin, origin, candidate.session, candidate.api), beforeCommit,
                    save = { persistence.commitPair(origin, candidate.session, it) },
                    published = { pairAttempt = null; paired(candidate.session) })
            } catch (error: CancellationException) {
                throw error
            } catch (error: Exception) {
                if (generation == expected) pairing(false, pairingFailureMessage(error))
            } finally {
                if (pairJob == currentCoroutineContext()[Job]) pairJob = null
            }
        }
        pairJob!!.start()
    }

    private fun pairingAttempt(scope: String, secret: String): PairAttempt {
        val key = MessageDigest.getInstance("SHA-256").digest((scope + "\n" + secret).toByteArray(Charsets.UTF_8))
            .joinToString("") { "%02x".format(it) }
        return pairAttempt?.takeIf { it.key == key }
            ?: PairAttempt(key, UUID.randomUUID().toString()).also { pairAttempt = it }
    }

    suspend fun changeAddress(origin: String, address: String, beforeCommit: () -> Unit,
        changed: (active: Boolean) -> Unit) {
        val owner = storedConnection(origin)?.let(::profileConnection) ?: throw unavailablePairing()
        val expected = generation
        val isActive = connection === owner
        fun read(): StoredSession { verifyGeneration(expected); return profileBound(owner) }

        owner.refreshGate.withLock {
            val stored = active(::read)
            val prior = requireNotNull(stored.session)
            val destination = factory(address)
            val challenge = UUID.randomUUID().toString()
            val proof = destination.addressProof(prior.deviceId, challenge)
            val expectedProof = serverAddressProof(address, prior, challenge)
            if (!MessageDigest.isEqual(expectedProof.toByteArray(Charsets.UTF_8), proof.toByteArray(Charsets.UTF_8))) {
                throw differentAddressOwner()
            }
            active(::read)
            val operation = stored.pendingRefreshId ?: UUID.randomUUID().toString().also { persistence.reserveRefresh(origin, it) }
            persistence.flush { read() }
            active(::read)
            val refreshed = try { destination.refresh(prior.refreshToken, operation) } catch (error: ApiFailure) {
                if (error.code == "refresh_invalid" || error.code == "device_revoked")
                    throw ApiFailure(401, FAILURE_ADDRESS_PAIRING, code = "address_pairing_missing")
                throw error
            }
            if (refreshed.apiVersion != 1 || !refreshed.matchesPairing(prior)) throw differentAddressOwner()
            val next = Connection(origin, address, refreshed, destination)
            suspend fun save(verify: () -> Unit) = persistence.commitServerAddress(origin, address, refreshed, verify)
            fun published() { pairAttempt = null; changed(isActive) }
            if (isActive) activate(expected, next, beforeCommit, save = ::save, published = ::published)
            else withContext(NonCancellable) {
                save { read() }
                profileConnections[origin] = next
                published()
            }
        }
    }

    private fun differentAddressOwner() = ApiFailure(409, FAILURE_ADDRESS_OWNER, code = "address_owner_mismatch")

    suspend fun switchServer(origin: String, beforeCommit: () -> Unit, switched: () -> Unit) {
        val target = requireNotNull(persistence.savedConnection(origin))
        check(pairJob?.isActive != true)
        val next = requireNotNull(profileConnection(target))
        activate(generation, next, beforeCommit, save = { persistence.selectServer(origin, it) },
            published = { pairAttempt = null; switched() })
    }

    private suspend fun activate(expected: Long, next: Connection, beforeCommit: () -> Unit,
        save: suspend (() -> Unit) -> Unit, published: () -> Unit) {
        currentCoroutineContext().ensureActive()
        withContext(NonCancellable) {
            verifyGeneration(expected)
            check(!changingConnection)
            changingConnection = true
            try {
                beforeCommit()
                save { verifyGeneration(expected) }
                generation++
                profileConnections[next.origin] = next
                connection = next
            } finally {
                changingConnection = false
            }
            published()
        }
    }

    private suspend fun commitRefresh(owner: Connection, next: Session, read: () -> StoredSession): String = withContext(NonCancellable) {
        // Once the server rotated access, settle the token for this session.
        // Receipt expiry or worker cancellation must not interrupt local publication.
        active(read)
        persistence.commitRefresh(owner.origin, next) { read() }
        active(read)
        owner.settlement = null
        if (!changingConnection && connection === owner) changed(next)
        next.accessToken
    }

    private suspend fun access(owner: Connection, read: () -> StoredSession, verify: suspend (StoredSession) -> Unit,
        rejectedToken: String? = null): String = owner.refreshGate.withLock {
        val stored = active(read)
        owner.settlement?.let { return@withLock commitRefresh(owner, it, read) }
        val session = requireNotNull(stored.session)
        if (stored.pendingRefreshId == null && (rejectedToken == null || session.accessToken != rejectedToken) &&
            session.accessExpiresAt > now() + 10_000) return@withLock session.accessToken
        verifyRequest(read, verify)
        val operation = stored.pendingRefreshId ?: UUID.randomUUID().toString().also { persistence.reserveRefresh(owner.origin, it) }
        // A cancelled write does not prove the reused ID is on disk.
        persistence.flush { read() }
        verifyRequest(read, verify)
        val refreshed = owner.api.refresh(session.refreshToken, operation)
        active(read)
        if (!refreshed.matchesPairing(session) || refreshed.apiVersion != 1)
            throw ApiFailure(401, "The server installation changed. Pair again.", code = "server_identity_changed")
        owner.settlement = refreshed
        commitRefresh(owner, refreshed, read)
    }

    override suspend fun <T> authorized(block: suspend MobileApi.(String) -> T): T = authorized({}, block)

    suspend fun <T> authorized(verify: suspend (StoredSession) -> Unit, block: suspend MobileApi.(String) -> T): T {
        val owner = connection ?: throw unavailablePairing()
        val expected = generation
        return authorize(owner, { bound(owner, expected) }, verify, block)
    }

    /** Push workers use the saved pairing, independently of foreground selection. */
    suspend fun <T> authorizedPushOn(origin: String, verify: suspend (StoredSession) -> Unit,
        block: suspend MobileApi.(String) -> T): T {
        val owner = connection?.takeIf { it.origin == origin }
            ?: persistence.savedConnection(origin)?.let(::profileConnection)
            ?: throw CancellationException("Pairing removed.")
        return authorize(owner, { profileBound(owner) }, verify, block)
    }

    /** A catalog read captures its saved pairing independently of foreground selection. */
    suspend fun <T> authorizedOn(origin: String, block: suspend MobileApi.(String) -> T): T =
        authorizedOnWithIdentity(origin) { token, _ -> block(token) }

    suspend fun <T> authorizedOnWithIdentity(origin: String, block: suspend MobileApi.(String, Identity) -> T): T {
        currentCoroutineContext().ensureActive()
        val owner = storedConnection(origin)?.let(::profileConnection) ?: throw unavailablePairing()
        return authorizeServer(owner, block)
    }

    fun captureServer(origin: String, verifyIdentity: (Identity) -> Unit = {}): AuthorizedSession {
        val owner = storedConnection(origin)?.let(::profileConnection) ?: throw unavailablePairing()
        return object : AuthorizedSession {
            override fun captureOwner(): () -> Unit = { profileBound(owner); Unit }
            override suspend fun <T> authorized(block: suspend MobileApi.(String) -> T): T =
                authorizeServer(owner) { token, identity -> verifyIdentity(identity); block(token) }
        }
    }

    private suspend fun <T> authorizeServer(owner: Connection, block: suspend MobileApi.(String, Identity) -> T): T {
        val read = { profileBound(owner) }
        return authorize(owner, read, {}) { token ->
            val reported = identity(token)
            active(read)
            requireHostIdentity(owner.identity, reported)
            block(token, reported)
        }
    }

    private fun unavailablePairing() = ApiFailure(503, "Access could not be refreshed. Your saved pairing and draft have been kept. Retry the connection.", true, "pairing_unavailable")
    private fun ApiFailure.unrecoverablePairing() = code == "device_revoked" || code == "server_identity_changed"

    private fun requireHostIdentity(session: Session, identity: Identity) {
        if (identity.serverId != session.serverId || identity.accountEpoch != session.accountEpoch || identity.apiVersion != 1) {
            throw ApiFailure(401, "Server identity changed. Pair again.", code = "server_identity_changed")
        }
    }

    private suspend fun <T> authorize(owner: Connection, read: () -> StoredSession,
        verify: suspend (StoredSession) -> Unit, block: suspend MobileApi.(String) -> T): T {
        try {
            val token = access(owner, read, verify)
            verifyRequest(read, verify)
            val result = try { block(owner.api, token) } catch (error: ApiFailure) {
                active(read)
                if (error.status != 401 || error.unrecoverablePairing()) throw error
                val next = access(owner, read, verify, rejectedToken = token)
                verifyRequest(read, verify)
                block(owner.api, next)
            }
            active(read)
            return result
        } catch (error: ApiFailure) {
            active(read)
            if (error.status == 401 && !error.unrecoverablePairing()) throw unavailablePairing()
            throw error
        }
    }

    fun observeIdentity(identity: Identity) {
        val owner = connection ?: throw CancellationException("Session changed.")
        val session = requireNotNull(bound(owner, generation).session)
        requireHostIdentity(session, identity)
        changed(persistence.observeCapabilities(identity.capabilities))
    }
}

internal data class LogoutCleanup(val localPending: Boolean = false, val localBusy: Boolean = false,
    val remotePending: Boolean = false, val logoutBusy: Boolean = false) {
    val busy get() = localBusy || logoutBusy
}

/** Foreground and background share one restored state and one access-refresh gate. */
internal class MobileSessionOwner(factory: (String) -> MobileApi, store: PrivateStore, now: () -> Long,
    computation: CoroutineDispatcher, val activeConnectionChanged: (SavedState) -> Unit = {},
    val pairingRemoved: (SavedState) -> Unit = {}) {
    val persistence = PrivateStateRepository(store, now, computation)
    val sessions = SessionRepository(factory, persistence, now)
    val logoutCleanup = MutableStateFlow(LogoutCleanup())
    var logoutJob: Job? = null
    var pendingRemoteLogouts: Map<String, suspend () -> Unit> = emptyMap()
        set(value) {
            field = value
            logoutCleanup.update { it.copy(remotePending = value.isNotEmpty()) }
        }
    private val restoreGate = Mutex()
    private var restored = false

    suspend fun restore() = restoreGate.withLock {
        if (!restored) {
            persistence.restore()
            sessions.restore()
            restored = true
        }
    }
}
