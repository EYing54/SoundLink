package com.soundlink.transport

import org.bouncycastle.crypto.agreement.jpake.JPAKEParticipant
import org.bouncycastle.crypto.agreement.jpake.JPAKERound1Payload
import org.bouncycastle.crypto.agreement.jpake.JPAKERound2Payload
import org.bouncycastle.crypto.agreement.jpake.JPAKERound3Payload
import org.json.JSONArray
import org.json.JSONObject
import java.math.BigInteger
import java.security.KeyPair
import java.security.MessageDigest
import java.security.Signature
import java.util.Base64

internal fun digest(bytes: ByteArray): String =
    MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") {
        (it.toInt() and 255).toString(16).padStart(2, '0')
    }

// The participant identities bind the two device keys to this PIN exchange.
// A pinned TLS channel plus a fresh client signature are required on every connection.
internal class Handshake(
    private val serverId: String,
    private val keys: KeyPair,
    private val pairing: Boolean
) {
    private var expected = "challenge"
    private var participant: JPAKEParticipant? = null
    private val peer = "windows-" + serverId

    @Synchronized
    fun providePin(pin: String): String {
        require(expected == "waiting" && pin.matches(Regex("[0-9]{6}")))
        val password = pin.toCharArray()
        try {
            participant = JPAKEParticipant("android-" + digest(keys.public.encoded), password)
        } finally {
            password.fill('\u0000')
        }
        expected = "jp1"
        return JSONObject().put("wire", "confirm").toString()
    }

    @Synchronized
    fun accept(message: JSONObject): String? {
        require(expected == message.getString("wire"))
        return when (expected) {
            "challenge" -> {
                val nonce = message.getString("nonce")
                require(Base64.getDecoder().decode(nonce).size == 32)
                val pub = keys.public.encoded
                val key = Base64.getEncoder().encodeToString(pub)
                val signature = Signature.getInstance("SHA256withECDSA").apply {
                    initSign(keys.private)
                    update("soundlink/v1/$serverId/$nonce/$key".toByteArray(Charsets.US_ASCII))
                }.sign()
                expected = if (pairing) "pinRequired" else "ready"
                JSONObject().put("wire", if (pairing) "requestPairing" else "resume")
                    .put("key", key)
                    .put("signature", Base64.getEncoder().encodeToString(signature)).toString()
            }
            "pinRequired" -> {
                require(message.getLong("expiresInMs") in 1..15_000)
                expected = "waiting"
                null
            }
            "jp1" -> {
                val p = requireNotNull(participant)
                val local = p.createRound1PayloadToSend()
                val v = read(message, 6)
                p.validateRound1PayloadReceived(JPAKERound1Payload(peer, v[0], v[1],
                    arrayOf(v[2], v[3]), arrayOf(v[4], v[5])))
                reply("jp2", local.gx1, local.gx2, *local.knowledgeProofForX1, *local.knowledgeProofForX2)
            }
            "jp2" -> {
                val p = requireNotNull(participant)
                val local = p.createRound2PayloadToSend()
                val v = read(message, 3)
                p.validateRound2PayloadReceived(JPAKERound2Payload(peer, v[0], arrayOf(v[1], v[2])))
                reply("jp3", local.a, *local.knowledgeProofForX2s)
            }
            "jp3" -> {
                val p = requireNotNull(participant)
                val material = p.calculateKeyingMaterial()
                val local = p.createRound3PayloadToSend(material)
                p.validateRound3PayloadReceived(JPAKERound3Payload(peer, read(message, 1)[0]), material)
                participant = null
                reply("ready", local.macTag)
            }
            "ready" -> {
                expected = "complete"
                null
            }
            else -> throw IllegalStateException()
        }
    }

    private fun read(message: JSONObject, count: Int): List<BigInteger> {
        val values = message.getJSONArray("values")
        require(values.length() == count)
        return List(count) { i ->
            val bytes = Base64.getDecoder().decode(values.getString(i))
            val limit = when {
                count == 1 -> 32
                count == 6 && (i == 3 || i == 5) || count == 3 && i == 2 -> 33
                else -> 385
            }
            require(bytes.size in 1..limit && (count == 1 || bytes[0] >= 0))
            BigInteger(bytes)
        }
    }

    private fun reply(next: String, vararg values: BigInteger): String {
        val packet = JSONObject().put("wire", expected)
        val array = JSONArray()
        // Signed big-endian, as required for the confirmation tag on both runtimes.
        values.forEach { array.put(Base64.getEncoder().encodeToString(it.toByteArray())) }
        expected = next
        return packet.put("values", array).toString()
    }
}
