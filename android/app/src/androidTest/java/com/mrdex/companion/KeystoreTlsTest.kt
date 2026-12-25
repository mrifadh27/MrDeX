package com.mrdex.companion

import androidx.test.ext.junit.runners.AndroidJUnit4
import com.mrdex.companion.protocol.PairingCrypto
import com.mrdex.companion.protocol.toHex
import com.mrdex.companion.security.DeviceIdentity
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import java.net.InetAddress
import java.security.KeyStore
import java.security.cert.X509Certificate
import java.util.concurrent.atomic.AtomicReference
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLServerSocket
import javax.net.ssl.SSLSocket
import javax.net.ssl.X509TrustManager
import kotlin.concurrent.thread

/**
 * Runs on a device or emulator. Verifies the riskiest platform assumption of the companion protocol: that an
 * EC key generated inside the Android Keystore can act as a TLS server identity through the platform provider,
 * and that the certificate's SHA-256 fingerprint is what a client would pin.
 */
@RunWith(AndroidJUnit4::class)
class KeystoreTlsTest {
    private val alias = "mrdex_instrumented_test_identity"
    private lateinit var identity: DeviceIdentity

    private val acceptAnyForTest = object : X509TrustManager {
        override fun checkClientTrusted(chain: Array<X509Certificate>, authType: String) {}
        override fun checkServerTrusted(chain: Array<X509Certificate>, authType: String) {}
        override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
    }

    @Before
    fun setUp() {
        identity = DeviceIdentity(alias)
        identity.ensureCreated()
    }

    @After
    fun tearDown() {
        KeyStore.getInstance("AndroidKeyStore").apply { load(null) }.deleteEntry(alias)
    }

    @Test
    fun fingerprintIsTheSha256OfTheCertificateAndIsStable() {
        val fp = identity.fingerprint()
        assertEquals(32, fp.size)
        assertEquals(PairingCrypto.sha256(identity.certificate().encoded).toHex(), fp.toHex())
        assertEquals(fp.toHex(), identity.fingerprintHex())
        assertEquals(fp.toHex(), DeviceIdentity(alias).fingerprintHex()) // survives a new instance
    }

    @Test
    fun resetCreatesADifferentIdentity() {
        val before = identity.fingerprintHex()
        identity.reset()
        assertNotEquals(before, identity.fingerprintHex())
    }

    @Test
    fun keystoreBackedKeyCompletesATlsHandshakeAndClientSeesThePinnedCertificate() {
        val serverContext = identity.createSslContext(acceptAnyForTest)
        val server = serverContext.serverSocketFactory
            .createServerSocket(0, 1, InetAddress.getByName("127.0.0.1")) as SSLServerSocket
        server.needClientAuth = false // client-certificate auth is covered by the protocol tests on the host

        val serverError = AtomicReference<Throwable?>(null)
        val serverThread = thread(name = "tls-test-server") {
            try {
                server.accept().use { socket ->
                    (socket as SSLSocket).startHandshake()
                    socket.getOutputStream().write(42)
                    socket.getOutputStream().flush()
                }
            } catch (t: Throwable) {
                serverError.set(t)
            }
        }

        val seen = AtomicReference<String?>(null)
        val capturing = object : X509TrustManager {
            override fun checkClientTrusted(chain: Array<X509Certificate>, authType: String) {}
            override fun checkServerTrusted(chain: Array<X509Certificate>, authType: String) {
                seen.set(PairingCrypto.sha256(chain[0].encoded).toHex())
            }
            override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
        }
        val clientContext = SSLContext.getInstance("TLS").apply { init(null, arrayOf(capturing), null) }

        clientContext.socketFactory.createSocket(InetAddress.getByName("127.0.0.1"), server.localPort).use { raw ->
            val client = raw as SSLSocket
            client.soTimeout = 10_000
            client.startHandshake()
            assertEquals(42, client.getInputStream().read())
            assertTrue("negotiated ${client.session.protocol}", client.session.protocol in setOf("TLSv1.2", "TLSv1.3"))
        }

        serverThread.join(10_000)
        server.close()
        assertEquals(null, serverError.get())
        assertEquals(identity.fingerprintHex(), seen.get())
    }
}
