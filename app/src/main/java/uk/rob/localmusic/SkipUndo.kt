package uk.rob.localmusic

/** One-step undo for an explicit skip; indexes distinguish duplicate tracks. */
internal class SkipUndo {
    private data class Skipped(val from: Int, val to: Int, val positionMs: Long)
    private var skipped: Skipped? = null

    fun didSkipNext(from: Int, to: Int, positionMs: Long) {
        if (from >= 0 && to >= 0 && from != to) skipped = Skipped(from,to,positionMs.coerceAtLeast(0))
    }

    /** A rewind stays on the current item and deliberately retains the pending undo.
     * Any actual previous navigation consumes it, whether or not the target matches.
     */
    fun previousPosition(current: Int, previous: Int, navigates: Boolean): Long? {
        if (!navigates || current == previous) return null
        val undo = skipped
        skipped = null
        return undo?.takeIf { it.from == previous && it.to == current }?.positionMs
    }

    fun invalidate() { skipped = null }
}
