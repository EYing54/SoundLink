package com.soundlink.transport

import com.soundlink.LibraryAction
import com.soundlink.LibraryResult
import com.soundlink.commandPacket
import com.soundlink.libraryPacket
import com.soundlink.parseLibraryResult
import com.soundlink.parseState
import org.json.JSONObject
import java.security.KeyPair
import java.security.KeyPairGenerator
import java.security.spec.ECGenParameterSpec
import java.util.Base64
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import kotlin.system.exitProcess

// Exercise real WSS, both J-PAKE implementations, and the application callbacks.
// The JVM key here substitutes for the Android Keystore on a build machine.
fun main(args: Array<String>) {
    val process = ProcessBuilder(*args).redirectError(ProcessBuilder.Redirect.INHERIT).start()
    val input = process.inputStream.bufferedReader()
    val output = process.outputStream.bufferedWriter()
    fun command(s: String): String {
        output.write(s + "\n")
        output.flush()
        return checkNotNull(input.readLine())
    }
    try {
        val fingerprint = checkNotNull(input.readLine())
        var pc = PcDevice("probe", "127.0.0.1", command("start").toInt(), fingerprint)
        check(probeCertificate(pc.copy(id = "")) == pc.id)
        val generator = KeyPairGenerator.getInstance("EC").apply {
            initialize(ECGenParameterSpec("secp256r1"))
        }
        val phone = generator.generateKeyPair()
        val other = generator.generateKeyPair()
        class Session(pairing: Boolean = false, val keys: KeyPair = phone, target: PcDevice = pc) {
            val inbox = LinkedBlockingQueue<String>()
            val socket = LinkSocket(target, keys, pairing, { inbox.offer("ready") },
                { inbox.offer(it) }, { inbox.offer(it) }, { inbox.offer("pin:$it") }).also { it.start() }
            fun next(): String = checkNotNull(inbox.poll(20, TimeUnit.SECONDS)) { "timeout" }
            fun prompt(): String {
                val message = next()
                check(message.startsWith("pin:") && message.substringAfter(':').toLong() in 1..15_000) { message }
                val (pin, id, millis) = command("pending").split(' ')
                check(id == digest(keys.public.encoded) && millis.toLong() in 1..15_000)
                check(pin.matches(Regex("[0-9]{6}")))
                check(!socket.send("{}"))
                return pin
            }
            fun pair() {
                check(socket.providePin(prompt()))
                expect("ready")
            }
            fun expect(prefix: String) {
                val actual = next()
                check(actual.startsWith(prefix)) { "Expected $prefix, got " + actual.take(120) }
            }
            fun exchange(request: JSONObject, type: String): JSONObject {
                check(socket.send(request.put("v", 1).toString()))
                return JSONObject(next()).also { response ->
                    check(response.getInt("v") == 1 && response.getString("type") == type)
                }
            }
        }

        Session().expect("AUTH:")
        Session(target = pc.copy(id = "a".repeat(64))).expect("FINGERPRINT:")
        if (System.getenv("SOUNDLINK_TEST_PIN_LIMITS") == "1") {
            fun awaitReleased() {
                // An incorrect PIN may be rejected by the phone before the PC
                // receives the socket close. Wait for the peer's finally block.
                repeat(100) {
                    when (val state = command("state")) {
                        "0 False" -> return
                        "0 True" -> Thread.sleep(20)
                        else -> error("Unexpected authorization state: $state")
                    }
                }
                error("Outstanding PIN request was not released")
            }
            val timed = Session(true)
            timed.prompt()
            val start = System.nanoTime()
            Session(true, other).expect("PAIR:")
            check(command("state") == "0 True")
            timed.expect("PAIR:")
            check(TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - start) in 13_000..17_000)
            awaitReleased()
            val cancelled = Session(true)
            cancelled.prompt()
            check(command("cancel") == "ok")
            cancelled.expect("PAIR:")
            repeat(3) {
                val wrong = Session(true)
                val pin = wrong.prompt()
                check(wrong.socket.providePin((if (pin[0] == '0') "1" else "0") + pin.drop(1)))
                wrong.expect("PAIR:")
                awaitReleased()
            }
            check(command("state") == "0 False")
            Session(true, other).expect("PAIR:")
            println("PASS PIN prompt ownership, 15 s expiry, cancellation, wrong PIN, request rate limit")
            commandExit(output, process)
            exitProcess(0)
        }
        val paired = Session(true)
        paired.pair()
        check(command("state") == "1 False")
        check(paired.socket.send("""{"type":"hello"}"""))
        paired.expect("""{"type":"hello"}""")
        check(command("broadcast") == "ok")
        check(paired.next().length > 1024 * 1024)
        Session(keys = other).expect("AUTH:")
        println("PASS phone request, protected echo, 1 MiB broadcast, unpaired phone denied")
        check(command("stop") == "0")
        paired.next()
        pc = pc.copy(port = command("start").toInt())
        val resumed = Session()
        resumed.expect("ready")
        check(resumed.socket.send("{}"))
        resumed.expect("{}")
        check(command("protocol") == "ok")
        val hello = JSONObject().put("type", "hello")
        val initial = resumed.exchange(hello, "state")
        check(initial.getString("selected") == "web" && initial.getInt("volume") == 63)
        check(initial.getString("volumeEpoch") == "speaker")
        val web = initial.getJSONArray("sources").getJSONObject(0)
        check(web.getString("title") == "浏览器曲目" && web.getLong("positionMs") == 12500L)
        val art = JSONObject().put("type", "getArt").put("artId", "music-cover")
        check(resumed.exchange(art, "art").isNull("data"))
        val select = JSONObject().put("type", "command").put("id", "1")
            .put("action", "selectSource").put("target", "music").put("mode", "autoPlay")
            .put("epoch", "old")
        check(resumed.exchange(select, "result").getString("code") == "STALE_EPOCH")
        select.put("epoch", initial.getString("epoch"))
        repeat(2) {
            val result = resumed.exchange(select, "result")
            check(result.getString("status") == "ok" && result.getString("id") == "1")
            check(result.getLong("seq") == initial.getLong("seq") + 1)
        }
        val selected = resumed.exchange(hello, "state")
        check(selected.getString("selected") == "music" && selected.getLong("seq") == 42L)
        val music = selected.getJSONArray("sources").getJSONObject(1)
        check(music.getString("app") == "Spotify" && music.getString("playback") == "playing")
        val response = resumed.exchange(art, "art")
        check(response.getString("artId") == music.getString("artId"))
        val bytes = Base64.getDecoder().decode(response.getString("data"))
        check(bytes.size == 68 && bytes.sliceArray(1..3).decodeToString() == "PNG")
        println("PASS production Protocol.cs over WSS: hello/state, selectSource/result, getArt/art")
        val volume = JSONObject().put("type", "command").put("id", "volume")
            .put("action", "setVolume").put("value", 27).put("epoch", initial.getString("epoch"))
        check(resumed.exchange(volume, "result").getString("code") == "STALE_VOLUME")
        volume.put("volumeEpoch", "other")
        check(resumed.exchange(volume, "result").getString("code") == "STALE_VOLUME")
        volume.put("volumeEpoch", initial.getString("volumeEpoch"))
        check(resumed.exchange(volume, "result").getString("status") == "ok")
        check(resumed.exchange(hello, "state").getInt("volume") == 27)
        println("PASS WSS volume epoch and stale endpoint rejection")

        val switch = """{"v":1,"type":"command","id":"switch","epoch":"test","action":"selectSource","target":"b","mode":"autoPlay"}"""
        val phoneId = digest(phone.public.encoded)
        val otherId = digest(other.public.encoded)
        check(command("pause") == "ok")
        val stale = JSONObject().put("type", "command").put("id", "old-track").put("epoch", "test")
            .put("action", "next").put("target", "a").put("mediaId", "old")
        check(resumed.exchange(stale, "result").getString("code") == "STALE_MEDIA")
        println("PASS WSS playback command cannot skip a newly changed track")
        check(resumed.socket.send(switch))
        check(command("arrived") == "a.pause")
        check(command("stop") == "0")
        check(command("finish") == "a.pause")
        check(command("devices") == "$phoneId-")
        resumed.next()
        Session().expect("UNREACHABLE:")
        pc = pc.copy(port = command("start").toInt())
        println("PASS stop cancels an in-flight switch before play and preserves the saved phone")

        val first = Session().apply { expect("ready") }
        val samePhone = Session().apply { expect("ready") }
        val second = Session(true, other).apply { pair() }
        check(second.exchange(hello, "state").getString("epoch") == "test")
        check(command("devices").split(" ").toSet() == setOf("$phoneId+", "$otherId+"))
        check(command("active") == "-")
        check(command("protocol") == "ok")
        volume.put("epoch", first.exchange(hello,"state").getString("epoch"))
        check(second.exchange(volume.put("id","other"), "result").getString("status") == "ok")
        check(command("active") == otherId)
        check(first.exchange(hello, "state").getInt("volume") == 27)
        check(command("active") == otherId)
        check(first.exchange(volume.put("id","first"), "result").getString("status") == "ok")
        check(command("active") == phoneId)
        println("PASS last successful controller attribution among multiple phones")

        // Use phone production packet builders and response parsers against
        // the actual C# protocol and router, with account services substituted.
        check(command("library") == "ok")
        val libraryState = parseState(second.exchange(hello, "state"), receivedAt = 0L)
        val source = checkNotNull(libraryState.current)
        check(source.libraryName == "Spotify" && source.id == "music")
        fun request(action: LibraryAction, key: String? = null, target: String = source.id) =
            checkNotNull(libraryPacket(libraryState.epoch, target, action, key))
        fun Session.library(packet: JSONObject, expected: String = "OK"): LibraryResult {
            val reply = exchange(packet, "library")
            for (field in listOf("id", "target", "action")) {
                check(reply.getString(field) == packet.getString(field))
            }
            check(reply.getString("code") == expected) { "Expected $expected, got $reply" }
            val provider = if (packet.getString("target") == "music") "Spotify" else "YouTube Music"
            val parsed = parseLibraryResult(reply, provider)
            check((expected == "OK") == (parsed.error == null))
            return parsed
        }
        val queue = second.library(request(LibraryAction.Queue))
        check(queue.hint == "已加载队列" && queue.items.map { it.title } == listOf("夜航", "雨声"))
        check(queue.items.first().current && !queue.items.last().current)
        check(queue.items.all { it.artist == "Spotify" && it.canPlay && !it.canOpen && it.id.length == 32 })
        val more = second.library(request(LibraryAction.More, queue.more))
        check(more.more == null && more.items.single().title == "清晨")
        val list = second.library(request(LibraryAction.Playlists)).items.single()
        check(list.title == "收藏歌单" && list.canOpen && !list.canPlay)
        val songs = second.library(request(LibraryAction.Open, list.id)).items
        check(songs.first().title == "星河" && songs.first().canPlay && !songs.last().canPlay)
        second.library(request(LibraryAction.Play, songs.last().id), "UNSUPPORTED")
        check(command("active") == phoneId && command("plays").isEmpty())
        println("PASS WSS library queue, more, playlists, open and read-only rows with Android codecs")

        val play = request(LibraryAction.Play, songs.first().id)
        first.library(play, "STALE_MEDIA")
        first.library(request(LibraryAction.More, queue.more), "STALE_MEDIA")
        val own = first.library(request(LibraryAction.Queue)).items.first().id
        samePhone.library(request(LibraryAction.Play, own), "STALE_MEDIA")
        check(command("plays").isEmpty())
        second.library(play)
        second.library(play)
        second.library(request(LibraryAction.Play, queue.items.first().id)
            .put("id", play.getString("id")), "INVALID_ARGUMENT")
        check(command("plays") == "Spotify/星河" && command("active") == otherId)
        println("PASS WSS library handles bound to connection, duplicate play suppressed and controller tracked")

        second.library(request(LibraryAction.Queue).put("epoch", "obsolete"), "STALE_STATE")
        fun Session.selectOnly(target: String) {
            val result = exchange(commandPacket(libraryState.epoch, "selectSource", target), "result")
            check(result.getString("code") == "OK")
        }
        second.selectOnly("video")
        second.library(request(LibraryAction.Play, queue.items.first().id), "STALE_STATE")
        val videoState = parseState(second.exchange(hello, "state"), receivedAt = 0L)
        check(videoState.current?.libraryName == "YouTube Music")
        val videoQueue = second.library(request(LibraryAction.Queue, target = "video"))
        check(videoQueue.items.all { it.artist == "YouTube Music" })
        val denied = second.library(request(LibraryAction.Playlists, target = "video"), "AUTH_REQUIRED")
        check(denied.error == "请先授权自建歌单。")
        second.library(request(LibraryAction.Play, videoQueue.items.last().id, "video"))
        second.selectOnly("music")
        second.library(request(LibraryAction.Play, queue.items.first().id), "STALE_MEDIA")
        check(command("plays") == "Spotify/星河,YouTube Music/雨声")
        println("PASS WSS library provider routing, authorization hints and stale selection rejection")

        fun Session.holdList(): String {
            val message = request(LibraryAction.Playlists)
            check(command("slow-list") == "ok")
            check(socket.send(message.toString()))
            check(command("list-started") == "ok")
            return message.getString("id")
        }
        fun Session.promptReply(): JSONObject = JSONObject(
            checkNotNull(inbox.poll(3, TimeUnit.SECONDS)) { "Control blocked behind an unfinished library read" }
        )
        val blockedId = second.holdList()
        val pause = commandPacket(libraryState.epoch, "pause", source.id)
        val quieter = commandPacket(libraryState.epoch, "setVolume", value = 15,
            volumeEpoch = libraryState.volumeEpoch)
        check(second.socket.send(pause.toString()) && second.socket.send(quieter.toString()))
        for (message in listOf(pause, quieter)) {
            val reply = second.promptReply()
            check(reply.getString("type") == "result" && reply.getString("status") == "ok")
            check(reply.getString("id") == message.getString("id"))
        }
        check(second.exchange(hello, "state").getInt("volume") == 15)
        check(command("release-list") == "released")
        val released = second.promptReply()
        check(released.getString("id") == blockedId && released.getString("status") == "ok")
        println("PASS WSS pause, volume and state complete in order while a playlist read is blocked")

        val superseded = second.holdList()
        val latest = request(LibraryAction.Queue)
        check(second.socket.send(latest.toString()))
        val responses = List(2) { second.promptReply() }.associateBy { it.getString("id") }
        check(responses.getValue(superseded).getString("code") in setOf("STALE_STATE", "TIMEOUT"))
        check(responses.getValue(latest.getString("id")).getString("code") == "OK")
        check(command("list-cancelled") == "cancelled")
        val abandoned = Session().apply { expect("ready") }
        abandoned.holdList()
        abandoned.socket.cancel()
        check(command("list-cancelled") == "cancelled")
        println("PASS WSS supersession and disconnect cancel provider reads")

        val saturated = Session().apply { expect("ready") }
        check(command("block-reads") == "ok")
        val burst = List(5) { request(LibraryAction.Queue) }
        burst.forEach { check(saturated.socket.send(it.toString())) }
        val limit = saturated.promptReply()
        check(limit.getString("code") == "RATE_LIMIT" && limit.getString("id") == burst.last().getString("id"))
        check(saturated.exchange(hello, "state").getInt("volume") == 15)
        saturated.socket.cancel()
        check(command("library") == "ok")
        println("PASS WSS bounded outstanding reads and responsive control path")

        val challenge = JSONObject(command("hold"))
        val oldResponse = checkNotNull(Handshake(pc.id, phone, false).accept(challenge))
        val preRemoval = Session(true)
        preRemoval.prompt()
        samePhone.holdList()
        check(command("queue") == "ok")
        check(first.socket.send(switch))
        check(command("arrived") == "a.next")
        check(command("remove $phoneId") == "1")
        check(command("list-cancelled") == "cancelled")
        check(command("finish") == "a.next")
        check(command("devices") == "$otherId+")
        first.next()
        samePhone.next()
        Session().expect("AUTH:")
        preRemoval.expect("PAIR:")
        check(command("active") == otherId)
        check(second.exchange(hello, "state").getString("epoch") == "test")
        println("PASS selective revocation cancels queued work and all sessions of only that phone")
        val pairedAgain = Session(true).apply { pair() }
        check(JSONObject(command("release $oldResponse")).getString("wire") == "denied")
        check(second.exchange(hello, "state").getString("epoch") == "test")
        println("PASS an old handshake cannot recover authorization after a fresh pairing")

        check(command("pause") == "ok")
        check(pairedAgain.socket.send(switch))
        check(command("arrived") == "a.pause")
        check(command("forget") == "0")
        check(command("finish") == "a.pause")
        check(command("devices").isEmpty())
        pairedAgain.next()
        second.next()
        Session().expect("AUTH:")
        Session(keys = other).expect("AUTH:")
        println("PASS stop, restart, passwordless reconnect, revoke and disconnect")
        val removed = Session(true).apply { pair() }
        val same = Session().apply { expect("ready") }
        removed.exchange(JSONObject().put("type","unpair"), "unpaired")
        same.next()
        Session().expect("AUTH:")
        check(command("state") == "0 False")
        println("PASS phone revocation removes its other connections and blocks resume")
        commandExit(output, process)
    } catch (e: Throwable) {
        process.destroyForcibly()
        e.printStackTrace()
        exitProcess(1)
    }
    exitProcess(0)
}

private fun commandExit(output: java.io.BufferedWriter, process: Process) {
    output.write("exit\n")
    output.flush()
    check(process.waitFor(5, TimeUnit.SECONDS) && process.exitValue() == 0)
}
