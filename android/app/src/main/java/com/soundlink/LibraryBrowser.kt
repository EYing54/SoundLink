package com.soundlink

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import org.json.JSONObject

internal enum class LibraryView { Queue, Playlists, Tracks }

internal data class LibraryPage(
    val view: LibraryView = LibraryView.Queue,
    val playlist: LibraryItem? = null,
    val items: List<LibraryItem> = emptyList(),
    val more: String? = null,
    val loading: LibraryAction? = null,
    val error: String? = null,
    val hint: String? = null
)

/** Exists only in memory. A reply must still belong to the open drawer, PC session and source. */
internal class LibraryBrowser(
    private val scope: CoroutineScope,
    private val media: () -> MediaState?,
    private val send: (JSONObject) -> Unit
) {
    private data class Owner(val epoch: String, val target: String, val provider: String)
    private data class Request(val id: String, val action: LibraryAction)
    private var owner by mutableStateOf<Owner?>(null)
    private var request: Request? = null
    private var timer: Job? = null
    private var parent: LibraryPage? = null
    private var queueMediaId: String? = null

    var page by mutableStateOf(LibraryPage())
        private set

    private fun selection(): Owner? {
        val state = media() ?: return null
        val selected = state.current ?: return null
        return Owner(state.epoch, selected.id, selected.libraryName ?: return null)
    }

    fun belongsTo(source: Source): Boolean = owner?.let {
        it.target == source.id && it.provider == source.libraryName
    } == true

    fun show(source: Source) {
        val selected = selection()
        if (selected == null || selected.target != source.id || selected.provider != source.libraryName) return
        if (owner == selected) return
        close()
        owner = selected
        refresh()
    }

    /** Only a visible queue follows track changes. Playing already has its own delayed refresh. */
    fun mediaChanged(source: Source) {
        val selected = owner ?: return
        if (page.view != LibraryView.Queue || page.loading == LibraryAction.Play ||
            !belongsTo(source) || selection() != selected || media()?.current?.mediaId != source.mediaId ||
            queueMediaId == source.mediaId) return
        // Drop stale tickets immediately, but collapse successive metadata changes into one read.
        cancel()
        queueMediaId = source.mediaId
        page = LibraryPage(loading = LibraryAction.Queue)
        timer = scope.launch {
            delay(650L)
            if (owner == selected && selection() == selected) fetch(LibraryAction.Queue)
        }
    }

    private fun cancel() {
        timer?.cancel()
        timer = null
        request = null
    }

    fun close() {
        cancel()
        owner = null
        queueMediaId = null
        parent = null
        page = LibraryPage()
    }

    fun switch(view: LibraryView) {
        if (owner == null || view == LibraryView.Tracks || page.loading == LibraryAction.Play) return
        cancel()
        parent = null
        page = LibraryPage(view)
        refresh()
    }

    fun back() {
        val previous = parent ?: return
        cancel()
        page = previous
        parent = null
    }

    fun refresh() {
        if (page.loading != null) return
        when (page.view) {
            LibraryView.Queue -> fetch(LibraryAction.Queue)
            LibraryView.Playlists -> fetch(LibraryAction.Playlists)
            LibraryView.Tracks -> fetch(LibraryAction.Open, page.playlist?.id)
        }
    }

    fun more() {
        if (page.loading != null) return
        page.more?.let { fetch(LibraryAction.More, it) }
    }

    fun open(item: LibraryItem) {
        if (page.loading != null || page.view != LibraryView.Playlists || !item.canOpen || item !in page.items) return
        parent = page
        page = LibraryPage(LibraryView.Tracks, playlist = item)
        refresh()
    }

    fun play(item: LibraryItem) {
        if (page.loading != null || !item.canPlay || item !in page.items) return
        fetch(LibraryAction.Play, item.id)
    }

    private fun fetch(action: LibraryAction, key: String? = null) {
        val selected = owner ?: return
        if (selection() != selected) return close()
        val msg = libraryPacket(selected.epoch, selected.target, action, key)
        if (msg == null) {
            page = page.copy(error = "列表已失效，请重新选择音源。")
            return
        }
        val pending = Request(msg.getString("id"), action)
        if (action == LibraryAction.Queue) queueMediaId = media()?.current?.mediaId
        request = pending
        page = page.copy(loading = action, error = null)
        timer = scope.launch {
            delay(12_000L)
            if (request == pending) {
                request = null
                page = page.copy(loading = null, error = libraryError("TIMEOUT", selected.provider))
            }
        }
        send(msg)
    }

    fun receive(input: JSONObject): Boolean {
        val pending = request ?: return false
        val selected = owner ?: return false
        if (input.optString("id") != pending.id || selected != selection()) return false
        if (input.optString("type") == "library") {
            if (input.optString("target") != selected.target || input.optString("action") != pending.action.wire) return false
        } else if (input.optString("type") != "result" || input.optString("status") != "error") return false
        cancel()
        val response = parseLibraryResult(input, selected.provider)
        if (response.error != null) {
            val code = input.optString("code")
            // A playlist ticket can expire. Retrying the same expired ticket will
            // never work, so let Refresh request a new list of account playlists.
            if (code == "AUTH_REQUIRED" || code == "DENIED" ||
                (code == "STALE_MEDIA" && pending.action == LibraryAction.Open)) {
                parent = null
                page = LibraryPage(if (page.view == LibraryView.Queue) LibraryView.Queue else LibraryView.Playlists)
            }
            page = page.copy(loading = null, error = response.error, hint = null)
        } else if (pending.action == LibraryAction.Play) {
            // The player may need a moment to publish the new queue after accepting play.
            timer = scope.launch {
                delay(800L)
                if (owner == selected && selection() == selected) {
                    parent = null
                    page = LibraryPage()
                    refresh()
                }
            }
        } else {
            val append = pending.action == LibraryAction.More
            val records = if (append) page.items + response.items else response.items
            page = page.copy(loading = null, items = records, hint = response.hint,
                more = response.more?.takeUnless { append && it == page.more })
        }
        return true
    }
}
