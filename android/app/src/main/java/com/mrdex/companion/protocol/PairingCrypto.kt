package com.mrdex.companion.protocol

import java.security.MessageDigest
import java.security.SecureRandom

/**
 * Numeric-comparison pairing primitives. See PROTOCOL.md "Pairing".
 *
 * The windows side (initiator, "Pc") commits to its nonce before it sees the phone's ("Ph") nonce, so a
 * man-in-the-middle cannot grind certificates until the two six-digit codes happen to match.
 */
object PairingCrypto {
    private val commitDomain = "MrDeX-commit-v1".toByteArray(Charsets.US_ASCII)
    private val sasDomain = "MrDeX-sas-v1".toByteArray(Charsets.US_ASCII)
    private val random = SecureRandom()

    fun newNonce(): ByteArray = ByteArray(32).also { random.nextBytes(it) }

    fun sha256(data: ByteArray): ByteArray = MessageDigest.getInstance("SHA-256").digest(data)

    fun commit(nonce: ByteArray): ByteArray = sha256(commitDomain + nonce)

    fun sas(fpPc: ByteArray, fpPh: ByteArray, noncePc: ByteArray, noncePh: ByteArray): String {
        val d = sha256(sasDomain + fpPc + fpPh + noncePc + noncePh)
        val n = ((d[0].toLong() and 0xFF) shl 24) or
            ((d[1].toLong() and 0xFF) shl 16) or
            ((d[2].toLong() and 0xFF) shl 8) or
            (d[3].toLong() and 0xFF)
        return (n % 1_000_000L).toString().padStart(6, '0')
    }

    fun constantTimeEquals(a: ByteArray, b: ByteArray): Boolean = MessageDigest.isEqual(a, b)
}
