package com.mrdex.companion.server

import com.mrdex.companion.protocol.PairingCrypto
import com.mrdex.companion.protocol.toHex
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import javax.net.ssl.X509TrustManager

/**
 * Certificate pinning instead of PKI: a client certificate is accepted at the TLS layer only if its
 * SHA-256 fingerprint was pinned at pairing, or while the owner has an open pairing window. Even in a
 * pairing window the connection gets no access until the owner confirms the six-digit code (see
 * ConnectionHandler); this check just keeps strangers off the application layer the rest of the time.
 */
class PinningTrustManager(
    private val isPinned: (fingerprintHex: String) -> Boolean,
    private val pairingOpen: () -> Boolean,
) : X509TrustManager {

    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) {
        val leaf = chain?.firstOrNull() ?: throw CertificateException("No client certificate presented")
        val fingerprint = PairingCrypto.sha256(leaf.encoded).toHex()
        if (isPinned(fingerprint) || pairingOpen()) return
        throw CertificateException("Client certificate is not trusted")
    }

    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
        throw CertificateException("This trust manager is for server-side use only")
    }

    override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
}
