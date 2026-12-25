package com.mrdex.companion.security

import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import java.io.File
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/**
 * Small encrypted blob store. Each file is AES-256-GCM encrypted under a key that lives in the Android
 * Keystore, so records such as the trusted-computer list are unreadable without the device's keystore.
 * File layout: [ivLength:1][iv][ciphertext+tag].
 */
class SecureStore(private val dir: File, private val alias: String = "mrdex_store_v1") {
    private val keyStore: KeyStore = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }

    init {
        dir.mkdirs()
    }

    @Synchronized
    private fun key(): SecretKey {
        (keyStore.getKey(alias, null) as? SecretKey)?.let { return it }
        val generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
        generator.init(
            KeyGenParameterSpec.Builder(alias, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build(),
        )
        return generator.generateKey()
    }

    @Synchronized
    fun write(name: String, plaintext: ByteArray) {
        require(name.matches(NAME)) { "invalid store name" }
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, key()) // Keystore generates a fresh random IV
        val iv = cipher.iv
        val ciphertext = cipher.doFinal(plaintext)
        val tmp = File(dir, "$name.tmp")
        tmp.outputStream().use {
            it.write(iv.size)
            it.write(iv)
            it.write(ciphertext)
        }
        Files.move(tmp.toPath(), File(dir, name).toPath(), StandardCopyOption.REPLACE_EXISTING, StandardCopyOption.ATOMIC_MOVE)
    }

    /** Returns null if the file is missing, truncated, or fails authentication. */
    @Synchronized
    fun read(name: String): ByteArray? {
        require(name.matches(NAME)) { "invalid store name" }
        val file = File(dir, name)
        if (!file.isFile) return null
        return try {
            val data = file.readBytes()
            val ivLen = data[0].toInt() and 0xFF
            val iv = data.copyOfRange(1, 1 + ivLen)
            val ciphertext = data.copyOfRange(1 + ivLen, data.size)
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.DECRYPT_MODE, key(), GCMParameterSpec(128, iv))
            cipher.doFinal(ciphertext)
        } catch (e: Exception) {
            null
        }
    }

    companion object {
        private val NAME = Regex("^[a-z0-9_]{1,32}\\.bin\$")
    }
}
