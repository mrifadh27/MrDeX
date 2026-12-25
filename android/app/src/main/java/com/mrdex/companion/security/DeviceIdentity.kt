package com.mrdex.companion.security

import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import com.mrdex.companion.protocol.PairingCrypto
import com.mrdex.companion.protocol.toHex
import java.math.BigInteger
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.SecureRandom
import java.security.cert.X509Certificate
import java.security.spec.ECGenParameterSpec
import java.util.Date
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLContext
import javax.net.ssl.X509TrustManager
import javax.security.auth.x500.X500Principal

/**
 * The phone's long-term TLS identity: a P-256 key generated inside the Android Keystore (hardware-backed
 * where the device supports it) plus the self-signed certificate Keystore creates for it. The private key
 * never leaves the Keystore. Computers pin [fingerprint] after pairing.
 */
class DeviceIdentity(private val alias: String = DEFAULT_ALIAS) {
    private val keyStore: KeyStore = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }

    @Synchronized
    fun ensureCreated() {
        if (!keyStore.containsAlias(alias)) generate()
    }

    private fun generate() {
        val now = System.currentTimeMillis()
        val spec = KeyGenParameterSpec.Builder(
            alias,
            KeyProperties.PURPOSE_SIGN or KeyProperties.PURPOSE_VERIFY,
        )
            .setAlgorithmParameterSpec(ECGenParameterSpec("secp256r1"))
            .setDigests(
                KeyProperties.DIGEST_NONE,
                KeyProperties.DIGEST_SHA256,
                KeyProperties.DIGEST_SHA384,
                KeyProperties.DIGEST_SHA512,
            )
            .setCertificateSubject(X500Principal("CN=MrDeX Device"))
            .setCertificateSerialNumber(BigInteger(63, SecureRandom()).add(BigInteger.ONE))
            .setCertificateNotBefore(Date(now - DAY_MS))
            .setCertificateNotAfter(Date(now + 20L * 365L * DAY_MS))
            .build()
        val generator = KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, "AndroidKeyStore")
        generator.initialize(spec)
        generator.generateKeyPair()
    }

    fun certificate(): X509Certificate {
        ensureCreated()
        return keyStore.getCertificate(alias) as X509Certificate
    }

    fun fingerprint(): ByteArray = PairingCrypto.sha256(certificate().encoded)

    fun fingerprintHex(): String = fingerprint().toHex()

    /** Deleting the key invalidates every computer's pin: all computers must pair again. */
    @Synchronized
    fun reset() {
        if (keyStore.containsAlias(alias)) keyStore.deleteEntry(alias)
        generate()
    }

    fun createSslContext(trustManager: X509TrustManager): SSLContext {
        ensureCreated()
        val kmf = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm())
        kmf.init(keyStore, null)
        return SSLContext.getInstance("TLS").apply {
            init(kmf.keyManagers, arrayOf(trustManager), SecureRandom())
        }
    }

    companion object {
        const val DEFAULT_ALIAS = "mrdex_identity_v1"
        private const val DAY_MS = 24L * 60L * 60L * 1000L
    }
}
