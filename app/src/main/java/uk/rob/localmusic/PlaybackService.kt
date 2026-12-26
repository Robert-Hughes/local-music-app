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
import org.json.JSONArray
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.session.LibraryResult
import androidx.media3.session.MediaLibraryService
import androidx.media3.session.MediaSession
import com.google.common.collect.ImmutableList
import com.google.common.util.concurrent.Futures
import com.google.common.util.concurrent.ListenableFuture
import com.google.common.util.concurrent.SettableFuture

class PlaybackService : MediaLibraryService() {
    private var session: MediaLibrarySession? = null
    private val handler=Handler(Looper.getMainLooper())
    private val resumePrefs by lazy { getSharedPreferences("playback_resume",MODE_PRIVATE) }
    private var savedQueue:List<String> = emptyList()
    private val checkpoint=object:Runnable {
        override fun run() { savePlayback();handler.postDelayed(this,10000) }
    }
    private fun savePlayback() {
        val player=session?.player?:return
        if(player.mediaItemCount==0)return
        val queue=(0 until player.mediaItemCount).map { player.getMediaItemAt(it).mediaId }
        val edit=resumePrefs.edit()
        if(queue!=savedQueue) {
            edit.putString("queue",JSONArray(queue).toString())
            savedQueue=queue
        }
        edit.putInt("index",player.currentMediaItemIndex)
            .putLong("position",player.currentPosition.coerceAtLeast(0))
            .putBoolean("shuffle",player.shuffleModeEnabled)
            .putInt("repeat",player.repeatMode).apply()
    }
    override fun onCreate() {
        super.onCreate()
        val player=ExoPlayer.Builder(this).build().apply {
            setAudioAttributes(AudioAttributes.DEFAULT,true)
            setHandleAudioBecomingNoisy(true)
            setWakeMode(C.WAKE_MODE_LOCAL)
        }
        val launch=PendingIntent.getActivity(this,0,Intent(this,MainActivity::class.java),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        session=MediaLibrarySession.Builder(this,player,Callback()).setSessionActivity(launch).build()
        player.addListener(object:Player.Listener {
            override fun onEvents(player:Player,events:Player.Events) {
                if(events.containsAny(Player.EVENT_TIMELINE_CHANGED,Player.EVENT_MEDIA_ITEM_TRANSITION,
                        Player.EVENT_POSITION_DISCONTINUITY,Player.EVENT_PLAY_WHEN_READY_CHANGED,
                        Player.EVENT_SHUFFLE_MODE_ENABLED_CHANGED,Player.EVENT_REPEAT_MODE_CHANGED))savePlayback()
            }
        })
        handler.postDelayed(checkpoint,10000)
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
        session?.let{it.player.release();it.release();session=null}
        super.onDestroy()
    }
    private fun folder(id:String,name:String,subtitle:String="",type:Int=MediaMetadata.MEDIA_TYPE_FOLDER_PLAYLISTS)=MediaItem.Builder().setMediaId(id).setMediaMetadata(
        MediaMetadata.Builder().setTitle(name).setSubtitle(subtitle).setIsBrowsable(true).setIsPlayable(false)
            .setMediaType(type).build()).build()

    private fun orderedLists(snap:Snapshot)=snap.lists.sortedWith(compareBy<MusicList>{
        when(it.name.lowercase()){ "main"->0;"all"->1;"christmas"->2;else->3 }
    }.thenBy{it.name.lowercase()})
    private fun scopedItem(track:Track,listId:String,index:Int)=MusicRepository.item(track).buildUpon().setMediaId("browse/$listId/$index/${Artwork.id(track.uri)}").build()
    private fun listFor(snap:Snapshot,listId:String)=if(listId=="tracks")snap.tracks else
        orderedLists(snap).getOrNull(listId.toIntOrNull()?:-1)?.tracks.orEmpty()
    private fun resolve(snap:Snapshot,item:MediaItem):Track? {
        val parts=item.mediaId.split("/")
        if(parts.size==4 && parts[0]=="browse")return listFor(snap,parts[1]).getOrNull(parts[2].toIntOrNull()?:-1)?.takeIf{Artwork.id(it.uri)==parts[3]}
        return snap.tracks.firstOrNull{it.uri==item.mediaId}
    }
    private inner class Callback:MediaLibrarySession.Callback {
        override fun onConnect(session:MediaSession,controller:MediaSession.ControllerInfo):MediaSession.ConnectionResult {
            val authorized=isAuthorized(controller)
            Log.d("LocalMusicAuto","Media controller connection: "+if(authorized)"accepted" else "rejected")
            return if(authorized)MediaSession.ConnectionResult.AcceptedResultBuilder(session).build()
                else MediaSession.ConnectionResult.reject()
        }
        override fun onPlaybackResumption(mediaSession:MediaSession,controller:MediaSession.ControllerInfo):ListenableFuture<MediaSession.MediaItemsWithStartPosition> {
            val future=SettableFuture.create<MediaSession.MediaItemsWithStartPosition>()
            val json=runCatching { JSONArray(resumePrefs.getString("queue","[]")) }.getOrNull()
            val previous=if(json==null)emptyList() else List(json.length()){json.optString(it)}
            if(previous.isEmpty())return Futures.immediateFailedFuture(IllegalStateException("No previous playback"))
            val index=resumePrefs.getInt("index",0)
            val position=resumePrefs.getLong("position",0)
            mediaSession.player.shuffleModeEnabled=resumePrefs.getBoolean("shuffle",false)
            mediaSession.player.repeatMode=resumePrefs.getInt("repeat",Player.REPEAT_MODE_OFF).coerceIn(0,2)
            MusicRepository.scan(this@PlaybackService){result->
                val indexByUri=result.getOrNull()?.tracks.orEmpty().associateBy{it.uri}
                val available=previous.mapIndexedNotNull{i,id->indexByUri[id]?.let{i to it}}
                if(available.isEmpty())future.setException(IllegalStateException("Previous music no longer available"))
                else {
                    val restoredIndex=available.indexOfFirst{it.first>=index}.let{if(it<0)available.lastIndex else it}
                    val restoredPosition=if(available[restoredIndex].first==index)position else 0L
                    future.set(MediaSession.MediaItemsWithStartPosition(available.map{MusicRepository.item(it.second)},restoredIndex,restoredPosition))
                }
            }
            return future
        }
        override fun onGetLibraryRoot(session:MediaLibrarySession,browser:MediaSession.ControllerInfo,params:LibraryParams?):ListenableFuture<LibraryResult<MediaItem>> {
            Log.d("LocalMusicAuto","Library root requested")
            val rootParams=LibraryParams.Builder().setExtras(Bundle().apply{
                putBoolean("android.media.browse.CONTENT_STYLE_SUPPORTED",true)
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
                    parentId=="root"->orderedLists(snap).mapIndexed{i,l->folder("playlist/$i",l.name,"${l.tracks.size} songs")}+
                        folder("tracks","Library","${snap.tracks.size} songs",MediaMetadata.MEDIA_TYPE_FOLDER_MIXED)
                    parentId=="tracks"->snap.tracks.mapIndexed{i,t->scopedItem(t,"tracks",i)}
                    parentId.startsWith("playlist/")->listFor(snap,parentId.substringAfter('/')).mapIndexed{i,t->scopedItem(t,parentId.substringAfter('/'),i)}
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
        override fun onAddMediaItems(mediaSession:MediaSession,controller:MediaSession.ControllerInfo,mediaItems:List<MediaItem>):ListenableFuture<List<MediaItem>> {
            val future=SettableFuture.create<List<MediaItem>>()
            MusicRepository.scan(this@PlaybackService){result->
                val snap=result.getOrNull()
                val items=if(snap==null)emptyList() else mediaItems.mapNotNull{item->resolve(snap,item)?.let(MusicRepository::item)}
                future.set(items)
            }
            return future
        }
        override fun onSetMediaItems(mediaSession:MediaSession,controller:MediaSession.ControllerInfo,mediaItems:List<MediaItem>,startIndex:Int,startPositionMs:Long):ListenableFuture<MediaSession.MediaItemsWithStartPosition> {
            val future=SettableFuture.create<MediaSession.MediaItemsWithStartPosition>()
            MusicRepository.scan(this@PlaybackService){result->
                val snap=result.getOrNull()
                val parts=mediaItems.singleOrNull()?.mediaId?.split("/")
                val scoped=parts?.size==4 && parts[0]=="browse"
                val tracks=if(snap==null)emptyList() else if(scoped && resolve(snap,mediaItems[0])!=null)listFor(snap,parts!![1]) else mediaItems.mapNotNull{resolve(snap,it)}
                val index=if(scoped)parts!![2].toIntOrNull()?:0 else startIndex
                val items=tracks.map(MusicRepository::item)
                future.set(MediaSession.MediaItemsWithStartPosition(items,if(items.isEmpty())0 else index.coerceIn(0,items.lastIndex),startPositionMs))
            }
            return future
        }
    }
}
