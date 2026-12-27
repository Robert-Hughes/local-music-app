package uk.rob.localmusic

import androidx.media3.common.ForwardingPlayer
import androidx.media3.common.MediaItem
import androidx.media3.common.Player
import androidx.media3.common.Timeline

/**
 * Shared transport semantics for every MediaSession controller, not just our Activity.
 * Natural progression is never recorded as a skip. The underlying player still owns
 * traversal (including shuffle/repeat), and ordinary Previous still rewinds first.
 */
internal class SkipUndoPlayer(private val engine: Player, private val undo: SkipUndo) : ForwardingPlayer(engine) {
    init {
        engine.addListener(object : Player.Listener {
            override fun onMediaItemTransition(mediaItem: MediaItem?,reason: Int) {
                if (reason != Player.MEDIA_ITEM_TRANSITION_REASON_SEEK) undo.invalidate()
            }
            override fun onTimelineChanged(timeline: Timeline,reason: Int) {
                if(reason==Player.TIMELINE_CHANGE_REASON_PLAYLIST_CHANGED)undo.invalidate()
            }
        })
    }

    private fun skipNext(action: () -> Unit) {
        val index=engine.currentMediaItemIndex
        val position=engine.currentPosition
        action()
        // ExoPlayer updates its masked position synchronously on the application thread.
        undo.didSkipNext(index,engine.currentMediaItemIndex,position)
    }

    override fun seekToNext()=skipNext { engine.seekToNext() }
    override fun seekToNextMediaItem()=skipNext { engine.seekToNextMediaItem() }

    private fun previous(navigates: Boolean, action: () -> Unit) {
        val target=engine.previousMediaItemIndex
        val position=undo.previousPosition(engine.currentMediaItemIndex,target,navigates)
        if(position!=null) engine.seekTo(target,position) else action()
    }

    override fun seekToPreviousMediaItem()=previous(engine.hasPreviousMediaItem() && !engine.isPlayingAd) {
        engine.seekToPreviousMediaItem()
    }

    override fun seekToPrevious() {
        val navigates=engine.hasPreviousMediaItem() && !engine.isPlayingAd &&
            ((engine.isCurrentMediaItemLive && !engine.isCurrentMediaItemSeekable) ||
                engine.currentPosition<=engine.maxSeekToPreviousPosition)
        previous(navigates) { engine.seekToPrevious() }
    }

    override fun seekTo(mediaItemIndex: Int, positionMs: Long) {
        if(mediaItemIndex!=engine.currentMediaItemIndex)undo.invalidate()
        engine.seekTo(mediaItemIndex,positionMs)
    }

    override fun seekToDefaultPosition(mediaItemIndex: Int) {
        if(mediaItemIndex!=engine.currentMediaItemIndex)undo.invalidate()
        engine.seekToDefaultPosition(mediaItemIndex)
    }

    override fun setShuffleModeEnabled(shuffleModeEnabled: Boolean) {
        if(shuffleModeEnabled!=engine.shuffleModeEnabled)undo.invalidate()
        engine.shuffleModeEnabled=shuffleModeEnabled
    }

    override fun setRepeatMode(repeatMode: Int) {
        if(repeatMode!=engine.repeatMode)undo.invalidate()
        engine.repeatMode=repeatMode
    }

    override fun stop() { undo.invalidate();engine.stop() }
}
