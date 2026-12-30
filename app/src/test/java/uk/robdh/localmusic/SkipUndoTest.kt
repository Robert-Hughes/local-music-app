package uk.robdh.localmusic

import androidx.media3.common.Player
import java.lang.reflect.Proxy
import org.junit.Assert.*
import org.junit.Test

class SkipUndoTest {
    @Test fun nextThenPreviousResumesAndConsumes() {
        val undo=SkipUndo()
        undo.didSkipNext(7,3,12_345)
        assertEquals(12_345L,undo.previousPosition(3,7,true))
        assertNull(undo.previousPosition(3,7,true))
    }
    @Test fun sameTrackRewindDoesNotConsume() {
        val undo=SkipUndo()
        undo.didSkipNext(7,3,12_345)
        assertNull(undo.previousPosition(3,7,false))
        assertEquals(12_345L,undo.previousPosition(3,7,true))
    }
    @Test fun unrelatedNavigationAndNewSkipInvalidateOrReplace() {
        val undo=SkipUndo()
        undo.didSkipNext(2,5,1200)
        assertNull(undo.previousPosition(5,1,true))
        assertNull(undo.previousPosition(5,2,true))
        undo.didSkipNext(2,5,1200)
        undo.didSkipNext(5,6,4100)
        assertEquals(4100L,undo.previousPosition(6,5,true))
        undo.didSkipNext(5,6,4100)
        undo.invalidate()
        assertNull(undo.previousPosition(6,5,true))
    }

    /** Exercise the shared Player wrapper with a fake engine, without a phone. */
    private class Engine {
        var index=0
        var position=42_123L
        var previous=0
        var next=1
        var hasPrevious=true
        var listener:Player.Listener?=null
        var shuffle=false
        var repeat=Player.REPEAT_MODE_OFF
        var lastSeek:Pair<Int,Long>?=null
        val player=Proxy.newProxyInstance(Player::class.java.classLoader,arrayOf(Player::class.java)) { _,method,args ->
            when(method.name) {
                "addListener" -> {listener=args!![0] as Player.Listener;null}
                "getCurrentMediaItemIndex" -> index
                "getCurrentPosition" -> position
                "getPreviousMediaItemIndex" -> previous
                "getNextMediaItemIndex" -> next
                "hasPreviousMediaItem" -> hasPrevious
                "getMaxSeekToPreviousPosition" -> 3000L
                "isPlayingAd","isCurrentMediaItemLive" -> false
                "isCurrentMediaItemSeekable" -> true
                "getShuffleModeEnabled" -> shuffle
                "setShuffleModeEnabled" -> {shuffle=args!![0] as Boolean;null}
                "getRepeatMode" -> repeat
                "setRepeatMode" -> {repeat=args!![0] as Int;null}
                "seekToNext","seekToNextMediaItem" -> {index=next;position=0;null}
                "seekToPreviousMediaItem" -> {index=previous;position=0;null}
                "seekToPrevious" -> {if(position<=3000){index=previous};position=0;null}
                "seekTo" -> {
                    if(args!!.size==2) {
                        index=args[0] as Int;position=args[1] as Long;lastSeek=index to position
                    } else position=args[0] as Long
                    null
                }
                "seekToDefaultPosition" -> {if(args?.size==1)index=args[0] as Int;position=0;null}
                else -> when(method.returnType) {
                    java.lang.Boolean.TYPE -> false
                    java.lang.Integer.TYPE -> 0
                    java.lang.Long.TYPE -> 0L
                    java.lang.Float.TYPE -> 0f
                    else -> null
                }
            }
        } as Player
    }

    @Test fun mediaItemTransportUsesOutgoingPosition() {
        val engine=Engine()
        val player=SkipUndoPlayer(engine.player,SkipUndo())
        player.seekToNextMediaItem()
        player.seekToPreviousMediaItem()
        assertEquals(0 to 42_123L,engine.lastSeek)
    }

    @Test fun genericTransportRewindsFirstThenUndoes() {
        val engine=Engine()
        val player=SkipUndoPlayer(engine.player,SkipUndo())
        player.seekToNext()
        engine.position=9000L
        player.seekToPrevious()
        assertEquals(1,engine.index)
        assertEquals(0L,engine.position)
        assertNull(engine.lastSeek)
        player.seekToPrevious()
        assertEquals(0 to 42_123L,engine.lastSeek)
    }

    @Test fun naturalProgressionAndExplicitJumpDoNotCreateUndo() {
        val engine=Engine()
        val player=SkipUndoPlayer(engine.player,SkipUndo())
        player.seekToNext()
        engine.listener!!.onMediaItemTransition(null,Player.MEDIA_ITEM_TRANSITION_REASON_AUTO)
        player.seekToPreviousMediaItem()
        assertNull(engine.lastSeek)
        assertEquals(0L,engine.position)

        engine.position=30_000L
        player.seekToNext()
        player.seekTo(3,0L)
        engine.lastSeek=null
        engine.index=1;engine.position=0
        player.seekToPreviousMediaItem()
        assertNull(engine.lastSeek)
    }

    @Test fun sameTrackSeekKeepsUndoAndChangingTraversalClearsIt() {
        val engine=Engine()
        val player=SkipUndoPlayer(engine.player,SkipUndo())
        player.seekToNext()
        player.seekTo(1,2000L)
        player.seekToPrevious()
        assertEquals(0 to 42_123L,engine.lastSeek)

        engine.position=50_000L
        player.seekToNext()
        player.shuffleModeEnabled=true
        engine.lastSeek=null
        player.seekToPreviousMediaItem()
        assertNull(engine.lastSeek)
    }
}
