package com.soundlink

import com.soundlink.transport.PcDevice
import java.net.InetAddress
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class PlayerContractTest {
    private val state = """
        {"v":1,"type":"state","epoch":"e7","seq":43,"selected":"s2",
         "sources":[{"id":"s1","app":"Chrome","playback":"playing"},
                    {"id":"s2","app":"Spotify","title":"夜航","playback":"paused",
                     "mediaId":"t2","canSeek":true,"positionMs":5100,"durationMs":123400}],
         "volume":42}
    """.trimIndent()

    @Test fun selectionIsIndependentOfActualPlayback() {
        val snapshot = parseState(JSONObject(state), 1000L)
        assertEquals("s2", snapshot.selected)
        assertTrue(snapshot.sources.first().playing)
        val source = requireNotNull(snapshot.current)
        assertFalse(source.playing)
        assertEquals("夜航", source.title)
        assertEquals(5100L, source.estimatedPosition(1000L))
        assertTrue(source.canSeek)
        assertEquals(42, snapshot.volume)
    }

    @Test fun localQueueReuseRequiresAnExplicitFlagAndTheSameSession() {
        val local = JSONObject(state)
        val src = local.getJSONArray("sources").getJSONObject(0)
        src.put("id", "launch:local").put("queue", org.json.JSONArray(
            """[{"id":"a","title":"A","current":true},{"id":"b","title":"B"}]"""))
        val original = parseState(local, 100)
        val queue = original.sources.first().queue
        val next = local.put("seq", 47).put("volume", 33).put("reuseLocalQueue", true)
        src.put("queue", org.json.JSONArray())
        val merged = requireNotNull(parseUpdate(next, original, 200))
        assertSame(queue, merged.sources.first().queue)
        assertTrue(merged.sources.first().queue.first().current)
        assertEquals(33, merged.volume)
        assertEquals(47L, merged.seq)
        assertTrue(merged.current!!.queue.isEmpty())
        assertNull(parseUpdate(next, null, 200))
        assertNull(parseUpdate(next, original.copy(epoch = "other"), 200))
        assertNull(parseUpdate(next, original.copy(sources = emptyList()), 200))
        src.remove("queue")
        assertSame(queue, parseUpdate(next, original, 200)!!.sources.first().queue)
        next.remove("reuseLocalQueue")
        assertTrue(parseUpdate(next, original, 200)!!.sources.first().queue.isEmpty())
    }

    @Test fun unknownFieldsAndUnavailableTimeline() {
        val body = JSONObject(state).put("selected", "s1").put("future", true)
        body.remove("volume")
        body.getJSONArray("sources").getJSONObject(0)
            .put("title", JSONObject.NULL).put("durationMs", 0).put("canSeek", true)
        val snapshot = parseState(body, 1)
        val source = requireNotNull(snapshot.current)
        assertNull(source.title)
        assertNull(source.duration)
        assertFalse(source.progressAvailable)
        assertFalse(source.canSeek)
        assertEquals(-1, snapshot.volume)
        body.put("selected", "deleted")
        assertNull(parseState(body, 1).current)
    }

    @Test fun commandsHaveUniqueIdsAndCorrectTargets() {
        val select = commandPacket("e7", "selectSource", "s2")
        val start = commandPacket("e7", "selectSource", "s2", selectOnly = false)
        assertEquals(1, select.getInt("v"))
        assertEquals("command", select.getString("type"))
        assertEquals("selectOnly", select.getString("mode"))
        assertEquals("autoPlay", start.getString("mode"))
        assertNotEquals(start.getString("id"), select.getString("id"))
        val seek = commandPacket("e7", "seek", "s2", "t2", 38002)
        assertEquals("s2", seek.getString("target"))
        assertEquals("t2", seek.getString("mediaId"))
        assertEquals(38002L, seek.getLong("value"))
        val volume = commandPacket("e7", "setVolume", value = 72)
        assertFalse(volume.has("target"))
        assertFalse(volume.has("mediaId"))
        assertFalse(volume.has("mode"))
    }

    @Test fun pinsOnlyUseAdvertisedTargetsAndMergeIntoLiveSessions() {
        val input = JSONObject(state).put("launchers", org.json.JSONArray("""
            [{"id":"launch:s","app":"Spotify","hint":"打开"},{"id":"launch:local","app":"本地音乐","hint":"音乐"}]
        """))
        input.getJSONArray("sources").getJSONObject(1).put("launcherId", "launch:s").put("app","Spotify.exe")
            .put("queue", org.json.JSONArray("""[{"id":"item1","title":"歌","current":true}]"""))
        val pinned = parseState(input, 2).withPins(setOf("launch:s","launch:local","untrusted"))
        assertEquals(listOf("s2","launch:local","s1"), pinned.sources.map { it.id })
        assertTrue(pinned.sources[1].canPlay)
        val item = requireNotNull(pinned.current).queue.single()
        assertEquals("Spotify", pinned.current?.app)
        assertTrue(item.current)
        assertEquals("item1", commandPacket("e7","playQueue","s2",item.id).getString("mediaId"))
        val empty = pinned.copy(sources = emptyList(), selected = null).withPins(setOf("launch:local"))
        assertEquals("launch:local", empty.current?.id)
    }

    @Test fun nearestPageTakesTheShortestPathIncludingWraparound() {
        for (count in 1..15) {
            for (page in 6000..6060) {
                for (index in 0 until count) {
                    val nearest = closestPage(page, index, count)
                    assertEquals(index, nearest % count)
                    assertTrue(kotlin.math.abs(page - nearest) <= count / 2)
                }
            }
        }
    }

    @Test fun manualAddressCannotInjectHostnamesOrExternalTargets() {
        val pc = requireNotNull(localPc(" 192.168.1.8:5023 "))
        assertEquals("192.168.1.8", pc.host)
        assertEquals(5023, pc.port)
        assertEquals(42818, localPc("10.0.0.2")?.port)
        listOf("192.168.1.1:0", "127.0.0.1", "https://example.org", "1.1.1.1", "10.0.0.0:65536",
            "10.0.256.1", "10.1.2", "172.32.1.2", "192.168.1.1:80@bad").forEach { assertNull(it, localPc(it)) }
    }

    @Test fun formatsElapsedTime() {
        assertEquals("0:00", timestamp(-10))
        assertEquals("0:59", timestamp(59999))
        assertEquals("1:00:01", timestamp(3601000))
    }

    @Test fun oldStateIsReadableButCannotChangeVolumeAndEndpointChangesCancelDrags() {
        val old = parseState(JSONObject(state), 1)
        assertNull(old.volumeEpoch)
        assertNull(volumeCommand(old, "headphones", 90))
        val current = old.copy(volumeEpoch = "speakers")
        assertNull(volumeCommand(current, "headphones", 90))
        assertNull(volumeCommand(current.copy(volume = -1), "speakers", 30))
        val first = requireNotNull(volumeCommand(current, "speakers", 88))
        val reverse = requireNotNull(volumeCommand(current, "speakers", 42))
        assertEquals(88, first.getInt("value"))
        assertEquals(42, reverse.getInt("value"))
        assertEquals("speakers", reverse.getString("volumeEpoch"))
        assertNotEquals(first.getString("id"), reverse.getString("id"))
        assertTrue(errorText("STALE_VOLUME").contains("音频输出"))
    }

    @Test fun playbackCanBeBoundToTheCurrentTrack() {
        for (action in listOf("play", "pause", "previous", "next")) {
            val request = commandPacket("e7", action, "s2", "t2")
            assertEquals("t2", request.getString("mediaId"))
            assertFalse(request.has("volumeEpoch"))
        }
    }

    @Test fun discoveryAcceptsOnlyLocalUnicastAndKeepsMultipleAddresses() {
        val entries = listOf("2001:db8::1", "fd00::4", "127.0.0.1", "0.0.0.0", "224.0.0.1",
            "192.168.1.2", "8.8.8.8", "100.64.1.2", "10.0.0.3", "192.168.1.2", "ff02::1")
        val candidates = localCandidates(entries.map(InetAddress::getByName))
        assertEquals(listOf("192.168.1.2", "100.64.1.2", "10.0.0.3"), candidates.take(3))
        assertEquals(4, candidates.size)
        assertEquals(InetAddress.getByName("fd00::4"), InetAddress.getByName(candidates.last()))
    }

    @Test fun aLateDiscoveryCanRecoverAnOldOrReassignedAddress() {
        val old = PcDevice("PC", "10.0.0.2", 42818, "a".repeat(64))
        val round = ConnectionRound(old)
        assertEquals(old, round.next(emptyList()))
        val wrong = old.copy(id = "b".repeat(64))
        assertNull(round.next(listOf(wrong)))
        val fresh = old.copy(host = "10.0.0.9")
        val fallback = fresh.copy(port = 49000)
        val discovered = listOf(wrong, old, fresh, fresh, fallback)
        assertEquals(fresh, round.next(discovered))
        assertEquals(fallback, round.next(discovered))
        assertNull(round.next(discovered))
    }
}
