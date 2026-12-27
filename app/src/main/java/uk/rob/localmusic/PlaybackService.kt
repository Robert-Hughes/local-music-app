package uk.rob.localmusic

import android.content.Intent
import android.app.PendingIntent
import android.os.Handler
import android.os.Looper
import android.os.Process
import android.util.Log
import android.net.Uri
import android.os.Bundle
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata
import androidx.media3.common.Player
import androidx.media3.common.PlaybackException
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.source.ShuffleOrder
import androidx.media3.session.CommandButton
import androidx.media3.session.LibraryResult
import androidx.media3.session.MediaLibraryService
import androidx.media3.session.SessionCommand
import androidx.media3.session.SessionResult
import androidx.media3.session.MediaSession
import com.google.common.collect.ImmutableList
import com.google.common.util.concurrent.Futures
import com.google.common.util.concurrent.ListenableFuture
import com.google.common.util.concurrent.SettableFuture

class PlaybackService : MediaLibraryService() {
    private var session: MediaLibrarySession? = null
    private var engine: ExoPlayer? = null
    private val skipUndo=SkipUndo()
    private val handler=Handler(Looper.getMainLooper())
    private val restoreGate = PlaybackRestoreGate()
    private var lastSaved: PlaybackCheckpoint? = null
    private var pendingResume: SettableFuture<MediaSession.MediaItemsWithStartPosition>? = null
    private var pendingResumeOrder: PendingResumeOrder? = null
    private var selectionAwaitingCallback = false
    private var selectionExpectedQueue: List<String>? = null
    private var shuffleChangedDuringStartup = false
    private var repeatChangedDuringStartup = false

    private data class ResolvedResume(val saved: PlaybackCheckpoint, val plan: PlaybackRestorePlan, val title: String?) {
        val items get() = plan.tracks.map(MusicRepository::item)
    }
    private data class PendingResumeOrder(val token: Long, val queue: List<String>, val order: List<Int>?)

    private val checkpoint=object:Runnable {
        override fun run() { savePlayback();handler.postDelayed(this,5000) }
    }
    private fun queueIds(player: Player) = (0 until player.mediaItemCount).map { player.getMediaItemAt(it).mediaId }
    private fun traversalOrder(player: Player): List<Int>? {
        if (!player.shuffleModeEnabled) return null
        val timeline=player.currentTimeline
        val order=mutableListOf<Int>()
        var index=timeline.getFirstWindowIndex(true)
        while(index!=C.INDEX_UNSET && order.size<timeline.windowCount) {
            order.add(index)
            index=timeline.getNextWindowIndex(index,Player.REPEAT_MODE_OFF,true)
        }
        return PlaybackRestoration.validOrder(order,player.mediaItemCount)
    }
    private fun savePlayback() {
        val player=session?.player?:return
        // Never persist the empty player, a half-applied selection or a passive restore.
        if(!restoreGate.canCheckpoint || player.mediaItemCount==0 || player.currentMediaItemIndex !in 0 until player.mediaItemCount)return
        val saved=PlaybackCheckpoint(queueIds(player),player.currentMediaItemIndex,
            player.currentPosition.coerceAtLeast(0),player.playlistMetadata.title?.toString(),
            player.shuffleModeEnabled,player.repeatMode,traversalOrder(player))
        if(saved==lastSaved)return
        PlaybackResumeStore.write(this,saved,lastSaved)
        lastSaved=saved
    }
    private fun resolveResume(saved: PlaybackCheckpoint, done: (ResolvedResume?)->Unit) {
        val tree=MusicRepository.root(this)
        fun readable(track: Track): Boolean = runCatching {
            contentResolver.openFileDescriptor(Uri.parse(track.uri),"r")?.use { true } ?: false
        }.getOrDefault(false)
        fun deliver(snap: Snapshot?) {
            val resolved=snap?.let {
                // Only probe the current candidate, not every file in a huge queue.
                // If it is unreadable, skip its URI and try another surviving item.
                var tracks=it.tracks
                var plan=PlaybackRestoration.resolve(saved,tracks)
                repeat(5) {
                    val candidate=plan ?: return@repeat
                    val current=candidate.tracks[candidate.index]
                    if(readable(current))return@let ResolvedResume(saved,candidate,saved.title
                        ?: CarBrowse.inferQueueTitle(snap.tracks,snap.lists,saved.queue))
                    tracks=tracks.filterNot { t -> t.uri==current.uri }
                    plan=PlaybackRestoration.resolve(saved,tracks)
                }
                null
            }
            handler.post { if(session!=null)done(resolved.takeIf { MusicRepository.root(this)==tree }) }
        }
        MusicRepository.scan(this) { result ->
            val snap=result.getOrNull()
            // Revalidate a stale cache before falling back, including the case
            // where the cached current file has vanished after the last scan.
            val available=snap?.tracks?.mapTo(hashSetOf(),Track::uri)
            val plan=snap?.let { PlaybackRestoration.resolve(saved,it.tracks) }
            val currentMissing=plan!=null && !readable(plan.tracks[plan.index])
            if(available!=null && (currentMissing || saved.queue.any { it !in available })) {
                MusicRepository.refresh(this) { fresh -> deliver(fresh.getOrNull() ?: snap) }
            } else deliver(snap)
        }
    }
    private fun configureResume(player: Player, restored: ResolvedResume) {
        if(!shuffleChangedDuringStartup)player.shuffleModeEnabled=restored.saved.shuffled
        if(!repeatChangedDuringStartup)player.repeatMode=restored.saved.repeatMode
        player.playlistMetadata=queueMetadata(restored.title)
    }
    private fun applyShuffleOrder(player: Player, order: List<Int>?) {
        val valid=PlaybackRestoration.validOrder(order,player.mediaItemCount) ?: return
        engine?.setShuffleOrder(ShuffleOrder.DefaultShuffleOrder(valid.toIntArray(),System.nanoTime()))
    }
    private fun restorePaused(player: Player, saved: PlaybackCheckpoint?, token: Long) {
        if(saved==null) { restoreGate.finishRestore(token,false);return }
        resolveResume(saved) { restored ->
            if(!restoreGate.canRestore(token,player.mediaItemCount==0))return@resolveResume
            if(restored!=null) {
                // A cold launch reconstructs the session, it never requests playback.
                player.playWhenReady=false
                configureResume(player,restored)
                player.setMediaItems(restored.items,restored.plan.index,restored.plan.positionMs)
                if(!shuffleChangedDuringStartup)applyShuffleOrder(player,restored.plan.shuffleOrder)
                player.prepare()
            }
            restoreGate.finishRestore(token,false)
            Log.i("LocalMusicAuto","Paused restore: "+(restored?.plan?.tracks?.size ?: 0)+" tracks")
        }
    }
    private fun cancelPendingResume() {
        val old=pendingResume ?: return
        pendingResume=null
        pendingResumeOrder=null
        // Media3 handles failed resumption by attempting play on the current player.
        // Cancel while it is still empty, before a newer selection is installed.
        old.cancel(false)
        session?.player?.let { if(it.mediaItemCount==0)it.playWhenReady=false }
    }
    private fun beginSelection(): Long {
        val token=restoreGate.beginSelection()
        skipUndo.invalidate()
        cancelPendingResume()
        selectionAwaitingCallback=false
        selectionExpectedQueue=null
        return token
    }
    private fun finishSelection(token: Long, applied: Boolean) {
        if(!restoreGate.finishSelection(token,applied))return
        selectionExpectedQueue=null
        selectionAwaitingCallback=false
        savePlayback()
    }
    private fun completeExplicitResume(player: Player) {
        val pending=pendingResumeOrder ?: return
        if(pending.token != restoreGate.token || !restoreGate.explicitPending) {
            pendingResumeOrder=null
            return
        }
        if(queueIds(player)!=pending.queue)return
        pendingResumeOrder=null
        pendingResume=null
        if(!shuffleChangedDuringStartup)applyShuffleOrder(player,pending.order)
        restoreGate.finishRestore(pending.token,true)
        savePlayback()
    }
    // Standard Media3 commands, with icons representing the current playback modes.
    // Android Auto chooses placement (transport row or overflow) for these preferences.
    private fun modeButtons(player:Player):List<CommandButton> {
        val shuffle=player.shuffleModeEnabled
        val repeat=player.repeatMode
        val repeatIcon=when(repeat) {
            Player.REPEAT_MODE_ONE->CommandButton.ICON_REPEAT_ONE
            Player.REPEAT_MODE_ALL->CommandButton.ICON_REPEAT_ALL
            else->CommandButton.ICON_REPEAT_OFF
        }
        val repeatLabel=when(repeat) {
            Player.REPEAT_MODE_ONE->"Repeat one"
            Player.REPEAT_MODE_ALL->"Repeat all"
            else->"Repeat off"
        }
        return listOf(
            CommandButton.Builder(if(shuffle)CommandButton.ICON_SHUFFLE_ON else CommandButton.ICON_SHUFFLE_OFF)
                .setDisplayName(if(shuffle)"Shuffle on" else "Shuffle off")
                .setPlayerCommand(Player.COMMAND_SET_SHUFFLE_MODE,!shuffle)
                .setSlots(CommandButton.SLOT_BACK_SECONDARY,CommandButton.SLOT_OVERFLOW).build(),
            CommandButton.Builder(repeatIcon)
                .setDisplayName(repeatLabel)
                .setPlayerCommand(Player.COMMAND_SET_REPEAT_MODE,(repeat+1)%3)
                .setSlots(CommandButton.SLOT_FORWARD_SECONDARY,CommandButton.SLOT_OVERFLOW).build()
        )
    }
    override fun onCreate() {
        super.onCreate()
        val player=ExoPlayer.Builder(this).build().apply {
            setAudioAttributes(AudioAttributes.Builder().setUsage(C.USAGE_MEDIA)
                .setContentType(C.AUDIO_CONTENT_TYPE_MUSIC).build(),true)
            setHandleAudioBecomingNoisy(true)
            setWakeMode(C.WAKE_MODE_LOCAL)
        }
        val launch=PendingIntent.getActivity(this,0,Intent(this,MainActivity::class.java),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        engine=player
        session=MediaLibrarySession.Builder(this,SkipUndoPlayer(player,skipUndo),Callback()).setSessionActivity(launch)
            .setMediaButtonPreferences(modeButtons(player)).build()
        player.addListener(object:Player.Listener {
            override fun onPlayWhenReadyChanged(playWhenReady:Boolean,reason:Int) {
                Log.i("LocalMusicAuto","PlayWhenReady=$playWhenReady reason=$reason")
            }
            override fun onPlaybackStateChanged(playbackState:Int) {
                Log.i("LocalMusicAuto","Playback state=$playbackState")
            }
            override fun onPlaybackSuppressionReasonChanged(playbackSuppressionReason:Int) {
                Log.i("LocalMusicAuto","Suppression reason=$playbackSuppressionReason")
            }
            override fun onIsPlayingChanged(isPlaying:Boolean) {
                Log.i("LocalMusicAuto","Is playing=$isPlaying")
            }
            override fun onPlayerError(error:PlaybackException) {
                Log.w("LocalMusicAuto","Playback error code="+error.errorCodeName)
            }
            override fun onEvents(player:Player,events:Player.Events) {
                if(events.containsAny(Player.EVENT_SHUFFLE_MODE_ENABLED_CHANGED,Player.EVENT_REPEAT_MODE_CHANGED))
                    session?.setMediaButtonPreferences(modeButtons(player))
                if(events.contains(Player.EVENT_TIMELINE_CHANGED)) {
                    completeExplicitResume(player)
                    val expected=selectionExpectedQueue
                    if(expected!=null && queueIds(player)==expected)finishSelection(restoreGate.token,true)
                }
                // Real playback may also start through a hardware media button.
                if(events.contains(Player.EVENT_PLAY_WHEN_READY_CHANGED) && player.playWhenReady && player.mediaItemCount>0)
                    restoreGate.transportChanged()
                if(events.containsAny(Player.EVENT_TIMELINE_CHANGED,Player.EVENT_MEDIA_ITEM_TRANSITION,
                        Player.EVENT_POSITION_DISCONTINUITY,Player.EVENT_PLAY_WHEN_READY_CHANGED,
                        Player.EVENT_SHUFFLE_MODE_ENABLED_CHANGED,Player.EVENT_REPEAT_MODE_CHANGED,Player.EVENT_PLAYLIST_METADATA_CHANGED))savePlayback()
            }
        })
        lastSaved=PlaybackResumeStore.read(this)
        restorePaused(player,lastSaved,restoreGate.startupToken)
        handler.postDelayed(checkpoint,5000)
        MusicRepository.scan(this) { result -> if(result.isSuccess) MusicRepository.refresh(this) }
    }
    // Media3 asks for the legacy browser binder using a placeholder controller
    // with an unknown UID. Authenticate the actual controller in onConnect.
    override fun onGetSession(controllerInfo:MediaSession.ControllerInfo):MediaLibrarySession?=session
    private fun isAuthorized(controller:MediaSession.ControllerInfo):Boolean =
        controller.uid==Process.myUid() || controller.isTrusted ||
            MediaHostAccess.isKnownSystemHost(this,controller.uid,controller.packageName)
    override fun onDestroy() {
        handler.removeCallbacks(checkpoint);savePlayback()
        restoreGate.close()
        cancelPendingResume()
        session?.let{it.player.release();it.release();session=null}
        engine=null
        super.onDestroy()
    }
    private fun folder(id:String,name:String,subtitle:String="",type:Int=MediaMetadata.MEDIA_TYPE_FOLDER_PLAYLISTS,artwork:PlaylistArt?=null)=MediaItem.Builder().setMediaId(id).setMediaMetadata(
        MediaMetadata.Builder().setTitle(name).setSubtitle(subtitle).setIsBrowsable(true).setIsPlayable(false)
            .setMediaType(type).apply {
                if(id=="tracks")setArtworkUri(Artwork.libraryUri())
                else artwork?.let { setArtworkUri(Artwork.playlistUri(it)) }
            }.build()).build()

    private fun orderedLists(snap:Snapshot)=snap.lists.sortedWith(compareBy<MusicList>{
        when(it.name.lowercase()){ "main"->0;"all"->1;"christmas"->2;else->3 }
    }.thenBy{it.name.lowercase()})
    private fun scopedItem(track:Track,listId:String,index:Int)=MusicRepository.item(track).buildUpon().setMediaId("browse/$listId/$index/${Artwork.id(track.uri)}").build()
    private fun playlistId(list:MusicList)=Artwork.id("playlist:"+list.name)
    private fun queueMetadata(title:String?):MediaMetadata =
        if(title.isNullOrBlank())MediaMetadata.EMPTY else MediaMetadata.Builder().setTitle(title)
            .setMediaType(MediaMetadata.MEDIA_TYPE_PLAYLIST).build()
    private fun listTitle(snap:Snapshot,id:String):String? =
        if(id=="tracks")"Library" else snap.lists.firstOrNull{playlistId(it)==id}?.name
    private fun listFor(snap:Snapshot,listId:String)=if(listId=="tracks")snap.tracks else
        orderedLists(snap).firstOrNull{playlistId(it)==listId}?.tracks.orEmpty()
    private fun action(listId:String,name:String,shuffle:Boolean)=MediaItem.Builder()
        .setMediaId("action/$listId/"+if(shuffle)"shuffle" else "play")
        .setMediaMetadata(MediaMetadata.Builder().setTitle(name).setIsPlayable(true)
            .setIsBrowsable(false).setMediaType(MediaMetadata.MEDIA_TYPE_PLAYLIST).build()).build()
    private fun browseList(snap:Snapshot,id:String):List<MediaItem> {
        val tracks=listFor(snap,id)
        if(tracks.isEmpty())return emptyList()
        val actions=listOf(action(id,"Play all",false),action(id,"Shuffle all",true))
        val entries=(0 until CarBrowse.directCount(tracks.size)).map{i->scopedItem(tracks[i],id,i)} +
            CarBrowse.sections(tracks.size).map{range->
            folder("range/$id/${range.first}", "Songs ${range.first+1}–${range.last+1}",
                "${range.count()} songs",MediaMetadata.MEDIA_TYPE_FOLDER_MIXED)
        }
        return actions+entries
    }
    private fun searchItems(snap:Snapshot,query:String):List<MediaItem> =
        CarBrowse.matchingLists(orderedLists(snap),query).filter{it.tracks.isNotEmpty()}.map{
            action(playlistId(it),"Play ${it.name}",false)
        } + CarBrowse.search(snap.tracks,query).map{scopedItem(it.value,"tracks",it.index)}
    private fun voiceSelection(snap:Snapshot,query:String):Pair<List<Track>,String> {
        if(query.isBlank())return orderedLists(snap).firstOrNull{it.name.equals("Main",true)}
            ?.let{it.tracks to it.name} ?: (snap.tracks to "Library")
        val lists=CarBrowse.matchingLists(orderedLists(snap),query)
        val exact=lists.firstOrNull{it.name.equals(query.trim(),true)}
        if(exact!=null)return exact.tracks to exact.name
        val matches=CarBrowse.search(snap.tracks,query).map{it.value}
        if(matches.isNotEmpty())return matches to "Search results"
        return lists.firstOrNull()?.let{it.tracks to it.name} ?: (emptyList<Track>() to "Search results")
    }
    private fun resolve(snap:Snapshot,item:MediaItem):Track? {
        val parts=item.mediaId.split("/")
        if(parts.size==4 && parts[0]=="browse")return listFor(snap,parts[1]).getOrNull(parts[2].toIntOrNull()?:-1)?.takeIf{Artwork.id(it.uri)==parts[3]}
        return snap.tracks.firstOrNull{it.uri==item.mediaId}
    }
    private inner class Callback:MediaLibrarySession.Callback {
        override fun onConnect(session:MediaSession,controller:MediaSession.ControllerInfo):MediaSession.ConnectionResult {
            val authorized=isAuthorized(controller)
            Log.d("LocalMusicAuto","Media controller connection: "+if(authorized)"accepted" else "rejected")
            return if(authorized)MediaSession.ConnectionResult.AcceptedResultBuilder(session).apply {
                if(controller.uid==Process.myUid())setAvailableSessionCommands(
                    MediaSession.ConnectionResult.DEFAULT_SESSION_AND_LIBRARY_COMMANDS.buildUpon()
                        .add(SessionCommand(CAR_TOKEN_COMMAND,Bundle.EMPTY))
                        .add(SessionCommand(CAR_QUEUE_COMMAND,Bundle.EMPTY)).build())
            }.build()
                else MediaSession.ConnectionResult.reject()
        }
        override fun onCustomCommand(session:MediaSession,controller:MediaSession.ControllerInfo,customCommand:SessionCommand,args:Bundle):ListenableFuture<SessionResult> {
            if(controller.uid!=Process.myUid())return Futures.immediateFuture(SessionResult(SessionResult.RESULT_ERROR_PERMISSION_DENIED))
            return when(customCommand.customAction) {
                CAR_TOKEN_COMMAND -> Futures.immediateFuture(SessionResult(SessionResult.RESULT_SUCCESS,Bundle().apply {
                    putParcelable("token",session.platformToken)
                }))
                CAR_QUEUE_COMMAND -> {
                    val p=session.player
                    val t=p.currentTimeline
                    val order=mutableListOf<Int>()
                    var index=t.getFirstWindowIndex(p.shuffleModeEnabled)
                    while(index!=C.INDEX_UNSET && order.size<t.windowCount) {
                        order.add(index)
                        index=t.getNextWindowIndex(index,Player.REPEAT_MODE_OFF,p.shuffleModeEnabled)
                    }
                    Futures.immediateFuture(SessionResult(SessionResult.RESULT_SUCCESS,Bundle().apply {
                        putIntArray("order",order.toIntArray())
                    }))
                }
                else -> super.onCustomCommand(session,controller,customCommand,args)
            }
        }
        override fun onPlaybackResumption(mediaSession:MediaSession,controller:MediaSession.ControllerInfo,isForPlayback:Boolean):ListenableFuture<MediaSession.MediaItemsWithStartPosition> {
            val saved=PlaybackResumeStore.read(this@PlaybackService)
                ?: return Futures.immediateFailedFuture(IllegalStateException("No previous playback"))
            val future=SettableFuture.create<MediaSession.MediaItemsWithStartPosition>()
            if(!isForPlayback) {
                // System UI may ask at boot for notification metadata only. This
                // request must not change the live player or supersede startup.
                resolveResume(saved) { restored ->
                    if(restored==null)future.setException(IllegalStateException("Previous music no longer available"))
                    else future.set(MediaSession.MediaItemsWithStartPosition(
                        listOf(MusicRepository.item(restored.plan.tracks[restored.plan.index])),0,restored.plan.positionMs))
                }
                return future
            }
            val player=mediaSession.player
            if(player.mediaItemCount>0) {
                // Never replace a queue already loaded by another interaction.
                return Futures.immediateFailedFuture(IllegalStateException("Playback queue already available"))
            }
            val token=restoreGate.beginExplicitResume()
                ?: return Futures.immediateFailedFuture(IllegalStateException("A new queue is being selected"))
            cancelPendingResume()
            pendingResume=future
            resolveResume(saved) { restored ->
                if(future.isCancelled || !restoreGate.canRestore(token,player.mediaItemCount==0)) {
                    if(!future.isDone)future.cancel(false)
                    return@resolveResume
                }
                if(restored==null) {
                    pendingResume=null
                    // The failed explicit request still must not replace the old checkpoint.
                    restoreGate.finishRestore(token,true)
                    future.setException(IllegalStateException("Previous music no longer available"))
                } else {
                    val items=restored.items
                    configureResume(player,restored)
                    pendingResumeOrder=PendingResumeOrder(token,items.map { it.mediaId },restored.plan.shuffleOrder)
                    // Media3 performs setMediaItems/prepare/play for a genuine explicit
                    // request. Install the saved shuffle order only on that timeline.
                    future.set(MediaSession.MediaItemsWithStartPosition(items,restored.plan.index,restored.plan.positionMs))
                    handler.post { if(session!=null)completeExplicitResume(player) }
                }
            }
            return future
        }
        override fun onGetLibraryRoot(session:MediaLibrarySession,browser:MediaSession.ControllerInfo,params:LibraryParams?):ListenableFuture<LibraryResult<MediaItem>> {
            Log.d("LocalMusicAuto","Library root requested")
            val rootParams=LibraryParams.Builder().setExtras(Bundle().apply{
                putBoolean("android.media.browse.CONTENT_STYLE_SUPPORTED",true)
                putBoolean("android.media.browse.SEARCH_SUPPORTED",true)
                putInt("android.media.browse.CONTENT_STYLE_BROWSABLE_HINT",1)
                putInt("android.media.browse.CONTENT_STYLE_PLAYABLE_HINT",1)
            }).build()
            return Futures.immediateFuture(LibraryResult.ofItem(folder("root","Local Music"),rootParams))
        }
        override fun onGetChildren(session:MediaLibrarySession,browser:MediaSession.ControllerInfo,parentId:String,page:Int,pageSize:Int,params:LibraryParams?):ListenableFuture<LibraryResult<ImmutableList<MediaItem>>> {
            val future=SettableFuture.create<LibraryResult<ImmutableList<MediaItem>>>()
            MusicRepository.scan(this@PlaybackService){result->
                val snap=result.getOrNull()
                val children=when{
                    snap==null->emptyList()
                    parentId=="root"->orderedLists(snap).map{l->folder("playlist/${playlistId(l)}",l.name,"${l.tracks.size} songs",artwork=l.artwork)}+
                        folder("tracks","Library","${snap.tracks.size} songs",MediaMetadata.MEDIA_TYPE_FOLDER_MIXED)
                    parentId=="tracks"->browseList(snap,"tracks")
                    parentId.startsWith("playlist/")->browseList(snap,parentId.substringAfter('/'))
                    parentId.startsWith("range/")->{
                        val parts=parentId.split("/")
                        val id=parts.getOrNull(1).orEmpty()
                        val start=parts.getOrNull(2)?.toIntOrNull()?:-1
                        val tracks=listFor(snap,id)
                        CarBrowse.section(tracks.size,start)?.map{i->scopedItem(tracks[i],id,i)}.orEmpty()
                    }
                    else->emptyList()
                }
                val start=(page.toLong()*pageSize).coerceIn(0,children.size.toLong()).toInt()
                val end=(start.toLong()+pageSize.coerceAtLeast(0)).coerceAtMost(children.size.toLong()).toInt()
                val resultPage=children.subList(start,end)
                Log.d("LocalMusicAuto","Browse page: "+(if(parentId=="root")"root" else if(parentId=="tracks")"tracks" else "playlist")+" ("+resultPage.size+" items)")
                future.set(LibraryResult.ofItemList(resultPage,params))
            }
            return future
        }
        override fun onSearch(session:MediaLibrarySession,browser:MediaSession.ControllerInfo,query:String,params:LibraryParams?):ListenableFuture<LibraryResult<Void>> {
            val future=SettableFuture.create<LibraryResult<Void>>()
            MusicRepository.scan(this@PlaybackService){result->
                val count=result.getOrNull()?.let{searchItems(it,query).size}?:0
                handler.post {
                    future.set(LibraryResult.ofVoid(params))
                    session.notifySearchResultChanged(browser,query,count,params)
                }
            }
            return future
        }
        override fun onGetSearchResult(session:MediaLibrarySession,browser:MediaSession.ControllerInfo,query:String,page:Int,pageSize:Int,params:LibraryParams?):ListenableFuture<LibraryResult<ImmutableList<MediaItem>>> {
            val future=SettableFuture.create<LibraryResult<ImmutableList<MediaItem>>>()
            MusicRepository.scan(this@PlaybackService){result->
                val items=result.getOrNull()?.let{searchItems(it,query)}.orEmpty()
                val start=(page.toLong()*pageSize).coerceIn(0,items.size.toLong()).toInt()
                val end=(start.toLong()+pageSize.coerceAtLeast(0)).coerceAtMost(items.size.toLong()).toInt()
                future.set(LibraryResult.ofItemList(items.subList(start,end),params))
            }
            return future
        }
        override fun onPlayerCommandRequest(session:MediaSession,controller:MediaSession.ControllerInfo,playerCommand:Int):Int {
            when(playerCommand) {
                Player.COMMAND_SET_MEDIA_ITEM,Player.COMMAND_CHANGE_MEDIA_ITEMS -> beginSelection()
                Player.COMMAND_SET_SHUFFLE_MODE -> {
                    if(session.player.mediaItemCount==0)shuffleChangedDuringStartup=true
                    restoreGate.transportChanged()
                }
                Player.COMMAND_SET_REPEAT_MODE -> {
                    if(session.player.mediaItemCount==0)repeatChangedDuringStartup=true
                    restoreGate.transportChanged()
                }
                Player.COMMAND_PLAY_PAUSE -> {
                    Log.i("LocalMusicAuto","Play/pause command from "+controller.packageName)
                    if(session.player.mediaItemCount>0)restoreGate.transportChanged()
                    else if(restoreGate.explicitPending) {
                        // A second play/pause request while the old empty-player
                        // resumption is in flight takes precedence (including pause).
                        val token=restoreGate.token
                        cancelPendingResume()
                        restoreGate.finishRestore(token,true)
                    }
                }
                Player.COMMAND_STOP -> {
                    if(restoreGate.explicitPending) {
                        val token=restoreGate.token
                        cancelPendingResume()
                        restoreGate.finishRestore(token,true)
                    }
                    restoreGate.transportChanged()
                }
                Player.COMMAND_SEEK_TO_DEFAULT_POSITION,
                Player.COMMAND_SEEK_IN_CURRENT_MEDIA_ITEM,Player.COMMAND_SEEK_TO_PREVIOUS_MEDIA_ITEM,
                Player.COMMAND_SEEK_TO_NEXT_MEDIA_ITEM,Player.COMMAND_SEEK_TO_PREVIOUS,
                Player.COMMAND_SEEK_TO_NEXT,Player.COMMAND_SEEK_TO_MEDIA_ITEM,
                Player.COMMAND_SEEK_BACK,Player.COMMAND_SEEK_FORWARD -> restoreGate.transportChanged()
            }
            return super.onPlayerCommandRequest(session,controller,playerCommand)
        }
        override fun onPlayerInteractionFinished(session:MediaSession,controller:MediaSession.ControllerInfo,playerCommands:Player.Commands) {
            // Direct queue mutations (e.g. clear/remove) have no onSetMediaItems callback.
            // For asynchronous replacements, checkpoint only the installed queue.
            if(restoreGate.selectionPending && !selectionAwaitingCallback &&
                playerCommands.containsAny(Player.COMMAND_SET_MEDIA_ITEM,Player.COMMAND_CHANGE_MEDIA_ITEMS)) {
                val expected=selectionExpectedQueue
                if(expected==null || queueIds(session.player)==expected)
                    finishSelection(restoreGate.token,true)
            }
            if(playerCommands.containsAny(Player.COMMAND_PLAY_PAUSE,Player.COMMAND_STOP,
                    Player.COMMAND_SET_SHUFFLE_MODE,Player.COMMAND_SET_REPEAT_MODE))savePlayback()
        }
        override fun onAddMediaItems(mediaSession:MediaSession,controller:MediaSession.ControllerInfo,mediaItems:List<MediaItem>):ListenableFuture<List<MediaItem>> {
            val token=beginSelection()
            selectionAwaitingCallback=true
            val future=SettableFuture.create<List<MediaItem>>()
            MusicRepository.scan(this@PlaybackService){result->
                val snap=result.getOrNull()
                val items=if(snap==null)emptyList() else mediaItems.flatMap{item->
                    val query=item.requestMetadata.searchQuery
                    if(query!=null)voiceSelection(snap,query).first.map(MusicRepository::item)
                    else listOfNotNull(resolve(snap,item)?.let(MusicRepository::item))
                }
                handler.post {
                    if(!restoreGate.isSelection(token) || session==null) {
                        future.setException(IllegalStateException("Superseded media selection"))
                    } else if(future.isCancelled || items.isEmpty()) {
                        finishSelection(token,false)
                        if(!future.isDone)future.set(items)
                    } else {
                        selectionAwaitingCallback=false
                        future.set(items)
                        // Media3 applies additions before reporting interaction finished.
                        // Do not checkpoint the previous queue while resolution is pending.
                        handler.post { if(session!=null)finishSelection(token,items.isNotEmpty()) }
                    }
                }
            }
            return future
        }
        override fun onSetMediaItems(mediaSession:MediaSession,controller:MediaSession.ControllerInfo,mediaItems:List<MediaItem>,startIndex:Int,startPositionMs:Long):ListenableFuture<MediaSession.MediaItemsWithStartPosition> {
            val token=beginSelection()
            selectionAwaitingCallback=true
            val future=SettableFuture.create<MediaSession.MediaItemsWithStartPosition>()
            MusicRepository.scan(this@PlaybackService){result->
                val snap=result.getOrNull()
                val parts=mediaItems.singleOrNull()?.mediaId?.split("/")
                val scoped=parts?.size==4 && parts[0]=="browse"
                val action=parts?.size==3 && parts[0]=="action" && parts[2] in listOf("play","shuffle")
                val query=mediaItems.singleOrNull()?.requestMetadata?.searchQuery
                val voice=if(snap!=null && query!=null)voiceSelection(snap,query) else null
                val tracks=when {
                    snap==null->emptyList()
                    action->listFor(snap,parts!![1])
                    scoped && resolve(snap,mediaItems[0])!=null->listFor(snap,parts!![1])
                    voice!=null->voice.first
                    else->mediaItems.mapNotNull{resolve(snap,it)}
                }
                val index=when {
                    action && tracks.isNotEmpty()->{
                        val shuffled=parts!![2]=="shuffle"
                        if(shuffled)tracks.indices.random() else 0
                    }
                    scoped->parts!![2].toIntOrNull()?:0
                    query!=null->0
                    else->startIndex
                }
                val items=tracks.map(MusicRepository::item)
                val title=when {
                    snap==null->null
                    action||scoped->listTitle(snap,parts!![1])
                    voice!=null->voice.second
                    controller.uid==Process.myUid()->mediaItems.firstOrNull()?.requestMetadata?.extras
                        ?.getString(CarBrowse.QUEUE_SOURCE_KEY)
                        ?: CarBrowse.inferQueueTitle(snap.tracks,snap.lists,tracks.map(Track::uri))
                    else->CarBrowse.inferQueueTitle(snap.tracks,snap.lists,tracks.map(Track::uri))
                }
                handler.post {
                    if(!restoreGate.isSelection(token) || session==null) {
                        future.setException(IllegalStateException("Superseded media selection"))
                    } else if(future.isCancelled || items.isEmpty()) {
                        finishSelection(token,false)
                        if(!future.isDone)future.setException(IllegalArgumentException("No matching playable items"))
                    } else {
                        mediaSession.player.playlistMetadata=queueMetadata(title)
                        if(action)mediaSession.player.shuffleModeEnabled=parts!![2]=="shuffle"
                        selectionExpectedQueue=items.map { it.mediaId }
                        selectionAwaitingCallback=false
                        future.set(MediaSession.MediaItemsWithStartPosition(items,index.coerceIn(0,items.lastIndex),startPositionMs))
                        handler.post {
                            if(session!=null && restoreGate.isSelection(token) && queueIds(mediaSession.player)==selectionExpectedQueue)
                                finishSelection(token,true)
                        }
                    }
                }
            }
            return future
        }
    }
}
