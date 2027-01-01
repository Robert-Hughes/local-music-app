package uk.robdh.localmusic

import android.content.ComponentName
import android.content.Intent
import android.media.session.MediaSession as PlatformSession
import android.os.Bundle
import android.support.v4.media.session.MediaSessionCompat
import androidx.car.app.CarAppService
import androidx.car.app.Screen
import androidx.car.app.Session
import androidx.car.app.SessionInfo
import androidx.car.app.constraints.ConstraintManager
import androidx.car.app.media.MediaPlaybackManager
import androidx.car.app.media.model.MediaPlaybackTemplate
import androidx.car.app.model.*
import androidx.car.app.validation.HostValidator
import androidx.core.content.ContextCompat
import androidx.core.graphics.drawable.IconCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.media3.common.MediaItem
import androidx.media3.common.Player
import androidx.media3.session.MediaController
import androidx.media3.session.SessionCommand
import androidx.media3.session.SessionToken
import androidx.annotation.OptIn
import androidx.media3.common.util.UnstableApi
import com.google.common.util.concurrent.ListenableFuture

internal const val CAR_TOKEN_COMMAND = "uk.robdh.localmusic.CAR_TOKEN"
internal const val CAR_QUEUE_COMMAND = "uk.robdh.localmusic.CAR_QUEUE"
internal const val SHOW_PLAYBACK = "androidx.car.app.media.action.SHOW_MEDIA_PLAYBACK"
private const val CAR_LOG_TAG = "LocalMusicAuto"

/** Pure queue pagination: display the current song immediately, then a bounded page. */
internal object QueueWindow {
    fun initial(order:List<Int>,current:Int,size:Int):Int=
        NativeCore.call("queue_initial","order" to order,"current" to current,"size" to size)
    fun page(order:List<Int>,start:Int,size:Int):List<Int> =
        NativeCore.call("queue_page","order" to order,"start" to start,"size" to size)
}

@OptIn(UnstableApi::class)
class LocalMusicCarService : CarAppService() {
    override fun createHostValidator(): HostValidator =
        HostValidator.Builder(this).addAllowedHosts(R.array.car_hosts_allowlist).build()
    override fun onCreateSession(sessionInfo: SessionInfo): Session {
        AutoDiagnostics.i(CAR_LOG_TAG, "CAL host created car session")
        return LocalMusicCarSession()
    }
}

@UnstableApi
internal class LocalMusicCarSession : Session() {
    var controller: MediaController? = null
        private set
    var snapshot: Snapshot? = null
        private set
    var ready = false
        private set
    var error: String? = null
        private set
    private var connection: ListenableFuture<MediaController>? = null
    private var pendingPlayback = false
    internal val diagnosticId = Integer.toHexString(System.identityHashCode(this))
    private val stages = mutableListOf<AutoDiagnostics.Stage>()
    private fun stage(name: String) = AutoDiagnostics.stage("CAL session $diagnosticId $name").also { stages += it }
    private val executor get() = ContextCompat.getMainExecutor(carContext)
    private val screens get() = carContext.getCarService(androidx.car.app.ScreenManager::class.java)

    private val playerListener = object : Player.Listener {
        override fun onEvents(player: Player, events: Player.Events) {
            if (events.containsAny(Player.EVENT_TIMELINE_CHANGED, Player.EVENT_MEDIA_ITEM_TRANSITION,
                    Player.EVENT_SHUFFLE_MODE_ENABLED_CHANGED, Player.EVENT_PLAYLIST_METADATA_CHANGED))
                (runCatching { screens.top }.getOrNull() as? MusicScreen)?.playerChanged()
        }
    }

    init {
        lifecycle.addObserver(LifecycleEventObserver { _, event ->
            AutoDiagnostics.d(CAR_LOG_TAG, "CAL session $diagnosticId lifecycle=$event ready=$ready")
            if (event == Lifecycle.Event.ON_DESTROY) {
                stages.forEach { it.finish("abandoned at session destroy") }
                stages.clear()
                AutoDiagnostics.i(CAR_LOG_TAG, "CAL session $diagnosticId destroyed; ready=$ready")
                controller?.removeListener(playerListener)
                connection?.let(MediaController::releaseFuture)
                controller = null
                ready = false
            }
        })
    }

    private fun refreshScreen() {
        runCatching { screens.top.invalidate() }
    }

    override fun onCreateScreen(intent: Intent): Screen {
        pendingPlayback = intent.action == SHOW_PLAYBACK
        AutoDiagnostics.i(CAR_LOG_TAG, "CAL session $diagnosticId create screen; playback requested=$pendingPlayback")
        if (connection == null) connect()
        return MusicScreen(this, MusicScreen.View.Home)
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        AutoDiagnostics.d(CAR_LOG_TAG, "CAL session $diagnosticId new intent; playback requested=${intent.action == SHOW_PLAYBACK}; ready=$ready")
        if (intent.action == SHOW_PLAYBACK) {
            if (ready) showPlayback() else pendingPlayback = true
        }
    }

    private fun connect() {
        val scan = stage("library snapshot")
        MusicRepository.scan(carContext) { result ->
            scan.finish(if (result.isSuccess) "available (${result.getOrNull()?.tracks?.size ?: 0} tracks)" else "failed")
            executor.execute {
                snapshot = result.getOrNull()
                if (snapshot == null) error = "Choose the Music folder on your phone"
                else refreshLibrary()
                refreshScreen()
            }
        }
        AutoDiagnostics.d(CAR_LOG_TAG, "CAL session $diagnosticId connecting to playback service")
        val controllerStage = stage("controller connection")
        val future = MediaController.Builder(carContext, SessionToken(carContext, ComponentName(carContext, PlaybackService::class.java)))
            .setListener(object : MediaController.Listener {
                override fun onDisconnected(controller: MediaController) {
                    AutoDiagnostics.w(CAR_LOG_TAG, "CAL session $diagnosticId controller disconnected; ready=$ready lifecycle=${lifecycle.currentState}")
                }
            }).buildAsync()
        connection = future
        future.addListener({
            if (lifecycle.currentState == Lifecycle.State.DESTROYED) return@addListener
            try {
                val c = future.get()
                controllerStage.finish("connected")
                controller = c
                c.addListener(playerListener)
                AutoDiagnostics.i(CAR_LOG_TAG, "CAL session $diagnosticId playback controller connected; requesting media token")
                val tokenStage = stage("media token request")
                val tokenFuture = try {
                    c.sendCustomCommand(SessionCommand(CAR_TOKEN_COMMAND, Bundle.EMPTY), Bundle.EMPTY)
                } catch (e: Exception) {
                    tokenStage.finish("failed before request")
                    throw e
                }
                tokenFuture.addListener({
                    if (lifecycle.currentState == Lifecycle.State.DESTROYED) return@addListener
                    try {
                        val tokenResult = tokenFuture.get()
                        tokenStage.finish("result=${tokenResult.resultCode}")
                        AutoDiagnostics.d(CAR_LOG_TAG, "CAL session $diagnosticId media token command result=${tokenResult.resultCode}")
                        val token = tokenResult.extras.getParcelable<PlatformSession.Token>("token")
                            ?: error("Media session token unavailable")
                        val registration = stage("media token registration")
                        try {
                            carContext.getCarService(MediaPlaybackManager::class.java)
                                .registerMediaPlaybackToken(MediaSessionCompat.Token.fromToken(token))
                            registration.finish("call returned")
                        } catch (e: Exception) {
                            registration.finish("failed")
                            throw e
                        }
                        ready = true
                        AutoDiagnostics.i(CAR_LOG_TAG, "CAL session $diagnosticId media playback token registration returned; ready=true")
                        refreshScreen()
                        if (pendingPlayback) { pendingPlayback = false; showPlayback() }
                    } catch (e: Exception) {
                        tokenStage.finish("failed")
                        AutoDiagnostics.e(CAR_LOG_TAG, "CAL session $diagnosticId media playback token registration failed", e)
                        error = "Playback controls unavailable"
                        refreshScreen()
                    }
                }, executor)
            } catch (e: Exception) {
                controllerStage.finish("failed")
                AutoDiagnostics.e(CAR_LOG_TAG, "CAL session $diagnosticId failed to connect to playback service", e)
                error = "Cannot connect to playback"
                refreshScreen()
            }
        }, executor)
    }

    fun refreshLibrary() {
        if(snapshot==null)return
        MusicRepository.refresh(carContext) { result -> executor.execute {
            if(lifecycle.currentState==Lifecycle.State.DESTROYED)return@execute
            if((runCatching { screens.top }.getOrNull() as? MusicScreen)?.view!=MusicScreen.View.Home)return@execute
            val fresh=result.getOrNull() ?: return@execute
            if(fresh!=snapshot) { snapshot=fresh; refreshScreen() }
        } }
    }

    fun showPlayback() {
        AutoDiagnostics.d(CAR_LOG_TAG, "CAL session $diagnosticId show playback; ready=$ready")
        if (!ready) { pendingPlayback = true; return }
        if ((runCatching { screens.top }.getOrNull() as? MusicScreen)?.view == MusicScreen.View.Playback) return
        if ((runCatching { screens.top }.getOrNull() as? MusicScreen)?.view == MusicScreen.View.Queue) { screens.pop(); return }
        if (screens.stackSize >= 4) screens.popToRoot()
        screens.push(MusicScreen(this, MusicScreen.View.Playback))
    }

    fun play(id: String) {
        val c = controller ?: return
        c.setMediaItem(MediaItem.Builder().setMediaId(id).build())
        c.prepare()
        c.play()
        showPlayback()
    }

    fun orderedLists():List<MusicList> = CarBrowse.orderedLists(snapshot?.lists.orEmpty())
    fun queueOrder(callback: (List<Int>, Boolean) -> Unit) {
        val c = controller ?: return callback(emptyList(), false)
        val f = c.sendCustomCommand(SessionCommand(CAR_QUEUE_COMMAND, Bundle.EMPTY), Bundle.EMPTY)
        f.addListener({
            val actual = runCatching { f.get().extras.getIntArray("order")?.toList() }.getOrNull()
            val valid=PlaybackRestoration.validOrder(actual,c.mediaItemCount)
            callback(valid ?: (0 until c.mediaItemCount).toList(),valid!=null)
        }, executor)
    }
    fun tracks(id: String) = if (id == "tracks") snapshot?.tracks.orEmpty()
        else orderedLists().firstOrNull { listId(it) == id }?.tracks.orEmpty()
    fun listId(list: MusicList) = Artwork.id("playlist:" + list.name)
}

@UnstableApi
internal class MusicScreen(private val model: LocalMusicCarSession, val view: View) : Screen(model.carContext) {
    sealed interface View {
        data object Home : View
        data class Playlist(val id: String, val title: String) : View
        data object Playback : View
        data object Queue : View
        data object Search : View
    }

    private var pageStart: Int? = null
    private var range: IntRange? = null
    private var searchQuery = ""
    private var searchSubmitted = false
    private var queue: List<Int> = emptyList()
    private var loadingQueue = view == View.Queue
    private var queueOrderKnown = false
    private val limit: Int
        get() = runCatching { carContext.getCarService(ConstraintManager::class.java)
            .getContentLimit(ConstraintManager.CONTENT_LIMIT_TYPE_LIST) }.getOrDefault(50).coerceAtLeast(5)
    private val pageSize get() = minOf(40, (limit - 2).coerceAtLeast(1))

    init {
        lifecycle.addObserver(LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_START && view == View.Queue) refreshQueue()
            if (event == Lifecycle.Event.ON_START && view == View.Home) model.refreshLibrary()
        })
    }

    fun playerChanged() {
        if (view == View.Queue) refreshQueue() else if (view == View.Playback) invalidate()
    }

    private fun refreshQueue() {
        model.queueOrder { newOrder, known ->
            if (lifecycle.currentState == Lifecycle.State.DESTROYED) return@queueOrder
            if (queue != newOrder) pageStart = null
            queue = newOrder
            queueOrderKnown = known
            loadingQueue = false
            invalidate()
        }
    }

    private fun icon(res: Int) = CarIcon.Builder(IconCompat.createWithResource(carContext, res)).build()
    private fun action(label: String, res: Int, click: () -> Unit) = Action.Builder().setTitle(label)
        .setIcon(icon(res)).setOnClickListener { click() }.build()
    private fun go(target: View) { screenManager.push(MusicScreen(model, target)) }
    private fun header(title: String, root: Boolean = false, search: Boolean = false): Header =
        Header.Builder().setTitle(title).setStartHeaderAction(if (root) Action.APP_ICON else Action.BACK).apply {
            if (search) addEndHeaderAction(action("Search", R.drawable.ic_search) { go(View.Search) })
            if (model.ready) addEndHeaderAction(action("Now playing", R.drawable.ic_play) { model.showPlayback() })
        }.build()

    private fun sectioned(header: Header, rows: List<Row>, loading: Boolean = false): SectionedItemTemplate =
        SectionedItemTemplate.Builder().setHeader(header).setAlphabeticalIndexingAllowed(false).apply {
            if (carContext.carAppApiLevel >= 9)
                setAlphabeticalIndexingStrategy(SectionedItemTemplate.ALPHABETICAL_INDEXING_DISABLED)
            if (loading) setLoading(true)
            else addSection(RowSection.Builder().setItems(rows.take(limit)).setNoItemsMessage("Nothing to display").build())
        }.build()

    private fun plain(title: String, subtitle: String? = null, click: (() -> Unit)? = null) =
        Row.Builder().setTitle(title).apply {
            if (subtitle != null) addText(subtitle)
            if (click != null) setOnClickListener { click() }
        }.build()

    private fun collectionArt(id: String, artwork: PlaylistArt?):CarIcon =
        if(artwork!=null) CarIcon.Builder(IconCompat.createWithContentUri(Artwork.playlistUri(artwork))).build()
        else icon(if(id=="tracks") R.drawable.car_library else R.drawable.car_playlist)

    private fun collection(id: String, title: String, count: Int, artwork: PlaylistArt? = null) = GridItem.Builder()
        .setTitle(title).setText("$count songs")
        .setImage(collectionArt(id, artwork), GridItem.IMAGE_TYPE_LARGE)
        .setOnClickListener { go(View.Playlist(id, title)) }.build()

    private fun trackRow(track: Track, id: String, index: Int): Row =
        trackRow(track,"browse/$id/$index/" + Artwork.id(track.uri))

    private fun trackRow(track: Track, mediaId: String): Row =
        Row.Builder().setTitle(track.title).addText(track.artist)
            .setImage(CarIcon.Builder(IconCompat.createWithContentUri(Artwork.uri(track))).build(), Row.IMAGE_TYPE_LARGE)
            .setOnClickListener { model.play(mediaId) }.build()

    private var lastTemplateState: String? = null

    override fun onGetTemplate(): Template {
        val type = when(view) {
            View.Home -> "home"
            View.Playback -> "playback"
            View.Queue -> "queue"
            View.Search -> "search"
            is View.Playlist -> "playlist"
        }
        val state = "$type ready=${model.ready} library=${model.snapshot != null} error=${model.error != null} queueLoading=$loadingQueue"
        if (lastTemplateState != state) {
            AutoDiagnostics.d(CAR_LOG_TAG, "CAL session ${model.diagnosticId} template requested: $state")
            lastTemplateState = state
        }
        return try {
            template()
        } catch (e: Exception) {
            AutoDiagnostics.e(CAR_LOG_TAG, "CAL session ${model.diagnosticId} template build failed: $type", e)
            throw e
        }
    }

    private fun template(): Template = when(val current = view) {
        View.Home -> {
            val snap = model.snapshot
            val h = header("Local Music", root = true, search = snap != null)
            if (snap == null || !model.ready) {
                if (model.error != null) sectioned(h, listOf(plain(model.error!!))) else sectioned(h, emptyList(), true)
            } else SectionedItemTemplate.Builder().setHeader(h).setAlphabeticalIndexingAllowed(false).apply {
                if (carContext.carAppApiLevel >= 9)
                    setAlphabeticalIndexingStrategy(SectionedItemTemplate.ALPHABETICAL_INDEXING_DISABLED)
                addSection(GridSection.Builder().setItemSize(GridSection.ITEM_SIZE_LARGE)
                    .setItems(model.orderedLists().map { collection(model.listId(it), it.name, it.tracks.size, it.artwork) } +
                        collection("tracks", "Library", snap.tracks.size)).build())
            }.build()
        }
        is View.Playlist -> {
            val tracks = model.tracks(current.id)
            val selected = range
            val h = header(if (selected == null) current.title else current.title + " - ${selected.first+1}-${selected.last+1}")
            val rows = mutableListOf<Row>()
            if (selected == null) {
                rows += Row.Builder().setTitle("Play all").setImage(icon(R.drawable.ic_play), Row.IMAGE_TYPE_ICON)
                    .setOnClickListener { model.play("action/${current.id}/play") }.build()
                rows += Row.Builder().setTitle("Shuffle all").setImage(icon(R.drawable.ic_shuffle), Row.IMAGE_TYPE_ICON)
                    .setOnClickListener { model.play("action/${current.id}/shuffle") }.build()
                val browse=CarBrowse.calBrowse(tracks.size,limit,pageSize)
                (0 until browse.direct).forEach { rows += trackRow(tracks[it], current.id, it) }
                val groups=browse.groups.map{it[0]..it[1]}
                val remaining = (limit - rows.size).coerceAtLeast(1)
                val firstGroup = (pageStart ?: 0).coerceIn(0, (groups.size - 1).coerceAtLeast(0))
                val slots = (remaining - 2).coerceAtLeast(1)
                if (firstGroup > 0) rows += plain("Earlier ranges") { pageStart = (firstGroup - slots).coerceAtLeast(0); invalidate() }
                groups.drop(firstGroup).take(slots).forEach { group ->
                    rows += plain("Songs ${group.first+1}-${group.last+1}", "${group.count()} songs") { range = group; invalidate() }
                }
                if (firstGroup + slots < groups.size) rows += plain("More ranges") { pageStart = firstGroup + slots; invalidate() }
            } else {
                rows += plain("All ranges") { range = null; invalidate() }
                selected.forEach { rows += trackRow(tracks[it], current.id, it) }
            }
            sectioned(h, rows)
        }
        View.Playback -> MediaPlaybackTemplate.Builder().setHeader(
            Header.Builder().setStartHeaderAction(Action.BACK)
                .setTitle(model.controller?.playlistMetadata?.title?.toString()?.ifBlank { "Now playing" } ?: "Now playing")
                .addEndHeaderAction(action("Queue", R.drawable.ic_queue) { go(View.Queue) }).build()
        ).build()
        View.Queue -> {
            val c = model.controller
            val title = c?.playlistMetadata?.title?.toString()?.let { "Queue - $it" } ?: "Queue"
            if (loadingQueue) sectioned(header(title), emptyList(), true)
            else if (c == null || queue.isEmpty()) sectioned(header(title), listOf(plain("No songs queued")))
            else {
                val start = pageStart ?: QueueWindow.initial(queue, c.currentMediaItemIndex, pageSize)
                val rows = mutableListOf<Row>()
                if (start > 0) rows += plain("Previous songs") { pageStart = (start - pageSize).coerceAtLeast(0); invalidate() }
                QueueWindow.page(queue, start, pageSize).forEachIndexed { offset, index ->
                    if (index < c.mediaItemCount) {
                        val md = c.getMediaItemAt(index).mediaMetadata
                        val current = index == c.currentMediaItemIndex
                        rows += Row.Builder().setTitle(md.title?.toString().orEmpty())
                            .apply { if(current) setEndImage(icon(R.drawable.car_queue_current), Row.IMAGE_TYPE_SMALL) }
                            .addText("${start + offset + 1} / ${queue.size} - " + md.artist?.toString().orEmpty())
                            .setImage(md.artworkUri?.let { CarIcon.Builder(IconCompat.createWithContentUri(it)).build() } ?: icon(R.drawable.ic_music), Row.IMAGE_TYPE_LARGE)
                            .setOnClickListener { c.seekToDefaultPosition(index); c.play(); model.showPlayback() }.build()
                    }
                }
                if (start + pageSize < queue.size) rows += plain("Next songs") { pageStart = start + pageSize; invalidate() }
                sectioned(header(title + if (c.shuffleModeEnabled && !queueOrderKnown) " (source order)" else ""), rows)
            }
        }
        View.Search -> {
            val callbacks = object : SearchTemplate.SearchCallback {
                override fun onSearchTextChanged(searchText: String) { /* Keep the host keyboard open; refresh results only when the query is submitted. */ }
                override fun onSearchSubmitted(searchText: String) { if(searchText != searchQuery) { searchQuery = searchText; pageStart = 0 }; searchSubmitted = true; invalidate() }
            }
            val scope = CarBrowse.searchScope(model.snapshot?.tracks.orEmpty(), searchQuery)
            val matches = scope.tracks
            val start = pageStart ?: 0
            val rows = mutableListOf<Row>()
            if(start > 0) rows += plain("Previous matches") { pageStart = (start-pageSize).coerceAtLeast(0); invalidate() }
            rows += matches.drop(start).take(pageSize).mapIndexed { offset, track -> trackRow(track, scope.idAt(start + offset)) }
            if(start+pageSize < matches.size) rows += plain("More matches") { pageStart = start+pageSize; invalidate() }
            if (carContext.carAppApiLevel >= 9) {
                SectionedItemTemplate.Builder()
                    .setSearchHeader(SearchHeader.Builder(callbacks).setStartHeaderAction(Action.BACK)
                        .setSearchHint("Search songs, artists or albums").setInitialSearchText(searchQuery)
                        .setShowKeyboardByDefault(!searchSubmitted)
                        .setEndHeaderActions(listOf(Action.Builder().setIcon(icon(R.drawable.ic_play)).setOnClickListener { model.showPlayback() }.build())).build())
                    .setAlphabeticalIndexingStrategy(SectionedItemTemplate.ALPHABETICAL_INDEXING_DISABLED)
                    .addSection(RowSection.Builder().setItems(rows).setNoItemsMessage(if (searchQuery.isBlank()) "Enter a search" else "No matches").build())
                    .build()
            } else
            SearchTemplate.Builder(callbacks).setHeaderAction(Action.BACK).setSearchHint("Search songs, artists or albums")
                .setShowKeyboardByDefault(!searchSubmitted)
                .setActionStrip(ActionStrip.Builder().addAction(action("Now playing", R.drawable.ic_play) { model.showPlayback() }).build())
                .setItemList(ItemList.Builder().setNoItemsMessage(if (searchQuery.isBlank()) "Enter a search" else "No matches").apply {
                    rows.forEach { addItem(it) }
                }.build()).build()
        }
    }
}
