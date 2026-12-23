package com.soundlink

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.cancel
import org.json.JSONArray
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.*
import org.junit.Test

class LibraryContractTest {
    private val key = "abcd".repeat(8)
    private val other = "1234".repeat(8)
    private val outgoing = mutableListOf<JSONObject>()
    private val scope = CoroutineScope(Dispatchers.Unconfined)
    private var media = parseState(JSONObject("""
        {"epoch":"boot","seq":1,"selected":"s",
         "sources":[{"id":"s","app":"player.exe","launcherId":"launch:spotify"},
                    {"id":"y","app":"桌面音乐","launcherId":"launch:ytmusic"},
                    {"id":"web","app":"Spotify"}]}
    """), 1L)
    private val browser = LibraryBrowser(scope, { media }) { outgoing.add(it) }
    private val source get() = requireNotNull(media.current)

    @After fun cleanup() { scope.cancel() }

    private fun result(request: JSONObject = outgoing.last(), rows: String = "[]") =
        JSONObject(request.toString()).put("status", "ok").put("items", JSONArray(rows))

    @Test fun noUrlsPathsOrExtraArgumentsCanBeSentAsLibraryKeys() {
        for (invalid in listOf("https://example.net/play", "file:///C:/song.mp3", "x".repeat(32),
            "../" + "a".repeat(29), "", "b".repeat(33))) {
            assertNull(libraryPacket("boot", "s", LibraryAction.Open, invalid))
            assertNull(libraryPacket("boot", "s", LibraryAction.More, invalid))
            assertNull(libraryPacket("boot", "s", LibraryAction.Play, invalid))
        }
        assertNull(libraryPacket("boot", "https://example.net", LibraryAction.Queue))
        assertNull(libraryPacket("boot", "s", LibraryAction.Open))
        assertNull(libraryPacket("boot", "s", LibraryAction.Queue, key))
        assertNull(libraryPacket("boot", "s", LibraryAction.Playlists, key))
        val request = requireNotNull(libraryPacket("boot", "s", LibraryAction.Play, key))
        assertEquals("library", request.getString("type"))
        assertEquals("play", request.getString("action"))
        assertEquals(key, request.getString("key"))
        assertEquals(setOf("v", "id", "type", "epoch", "target", "action", "key"), request.keys().asSequence().toSet())
    }

    @Test fun drawerOnlyFetchesMatchingSourcesAndDropsLateOrMisdirectedResponses() {
        assertEquals("Spotify", source.libraryName)
        browser.show(media.sources.last())
        assertTrue(outgoing.isEmpty())
        browser.show(source)
        browser.show(source)
        assertEquals(1, outgoing.size)
        val pending = outgoing.single()
        assertEquals("queue", pending.getString("action"))
        assertFalse(browser.receive(result().put("target", "y")))
        assertFalse(browser.receive(result().put("action", "play")))
        browser.switch(LibraryView.Playlists)
        assertFalse(browser.receive(result(pending)))
        media = media.copy(selected = "y")
        assertFalse(browser.receive(result()))
        browser.show(source)
        assertEquals("YouTube Music", source.libraryName)
        assertEquals("y", outgoing.last().getString("target"))
        media = media.copy(epoch = "other")
        assertFalse(browser.receive(result()))
        browser.close()
        browser.refresh()
        assertEquals(3, outgoing.size)
        assertTrue(browser.page.items.isEmpty())
        media = media.copy(selected = "web")
        assertNull(source.libraryName)
        browser.show(source)
        assertEquals(3, outgoing.size)
    }

    @Test fun playlistsPaginateAndOnlyAdvertisedActionsCanBePerformed() {
        browser.show(source)
        browser.switch(LibraryView.Playlists)
        assertTrue(browser.receive(result(rows = """
            [{"id":"$key","title":"收藏","canOpen":true,"canPlay":true}]
        """).put("more",other)))
        val playlist = browser.page.items.single()
        browser.more()
        browser.more()
        assertEquals(3, outgoing.size)
        assertEquals(other, outgoing.last().getString("key"))
        assertTrue(browser.receive(result(rows = """
            [{"id":"https://example.net","title":"无效条目","canOpen":true,"canPlay":true}]
        """).put("more","https://example.net")))
        assertEquals(2, browser.page.items.size)
        assertNull(browser.page.more)
        val malformed = browser.page.items.last()
        browser.play(malformed)
        browser.open(malformed)
        browser.play(playlist.copy(id = other))
        assertEquals(3, outgoing.size)
        browser.open(playlist)
        assertEquals(LibraryView.Tracks, browser.page.view)
        assertEquals("open", outgoing.last().getString("action"))
        assertEquals(key, outgoing.last().getString("key"))
        assertTrue(browser.receive(result(rows = """[{"id":"$other","title":"仅查看"}]""")))
        browser.play(browser.page.items.single())
        assertEquals(4, outgoing.size)
        browser.back()
        assertEquals(LibraryView.Playlists, browser.page.view)
        assertEquals(2, browser.page.items.size)
        browser.play(playlist)
        browser.play(playlist)
        assertEquals(5, outgoing.size)
        assertEquals("play", outgoing.last().getString("action"))
        assertEquals(key, outgoing.last().getString("key"))
        browser.receive(result().put("status","error").put("code","AUTH_REQUIRED"))
        assertTrue(browser.page.error!!.contains("授权"))
        assertTrue(browser.page.items.isEmpty())
        browser.refresh()
        browser.receive(result(rows = """[{"id":"$key","title":"旧歌单","canOpen":true}]"""))
        browser.open(browser.page.items.single())
        browser.receive(result().put("status","error").put("code","STALE_MEDIA"))
        browser.refresh()
        assertEquals("playlists", outgoing.last().getString("action"))
        assertFalse(outgoing.last().has("key"))
    }

    @Test fun pinnedTargetWithoutMediaAndProviderSpecificFeedback() {
        val launcher = Launcher("launch:ytmusic", "音乐", "已安装")
        media = media.copy(sources = emptyList(), selected = null, launchers = listOf(launcher))
            .withPins(setOf(launcher.id))
        browser.show(source)
        assertEquals("launch:ytmusic", outgoing.single().getString("target"))
        browser.receive(result().put("status","error").put("code","OFFLINE").put("hint","请启用桌面应用的接口。"))
        assertEquals("请启用桌面应用的接口。", browser.page.error)
        browser.refresh()
        browser.receive(result().put("status","error").put("code","UNSUPPORTED").put("hint",JSONObject.NULL))
        assertTrue(browser.page.error!!.contains("YouTube Music"))
    }
}
