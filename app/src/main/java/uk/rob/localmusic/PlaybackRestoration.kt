package uk.rob.localmusic

/** A URI sequence (including duplicates), original playlist index and transport state. */
internal data class PlaybackCheckpoint(
    val queue: List<String>,
    val index: Int,
    val positionMs: Long,
    val title: String?,
    val shuffled: Boolean,
    val repeatMode: Int,
    val shuffleOrder: List<Int>? = null
)

internal data class PlaybackRestorePlan(
    val tracks: List<Track>,
    val index: Int,
    val positionMs: Long,
    val shuffleOrder: List<Int>?
)

internal object PlaybackRestoration {
    fun validOrder(order: List<Int>?, count: Int): List<Int>? =
        order?.takeIf { it.size == count && it.toSet().size == count && it.all { i -> i in 0 until count } }

    /** Resolve against the selected library, retaining playlist order and duplicate entries.
     * If the saved track disappeared, prefer the next surviving track in the saved traversal.
     */
    fun resolve(saved: PlaybackCheckpoint, library: List<Track>): PlaybackRestorePlan? {
        if (saved.queue.isEmpty()) return null
        val byUri = library.associateBy { it.uri }
        val available = saved.queue.mapIndexedNotNull { index, uri -> byUri[uri]?.let { index to it } }
        if (available.isEmpty()) return null
        val mapping = available.mapIndexed { index, entry -> entry.first to index }.toMap()
        val savedIndex = saved.index.coerceIn(saved.queue.indices)
        val order = validOrder(saved.shuffleOrder, saved.queue.size)
        val traversal = if (saved.shuffled && order != null) order else saved.queue.indices.toList()
        val cursor = traversal.indexOf(savedIndex)
        val restoredIndex = mapping[savedIndex]
            ?: traversal.drop(cursor + 1).firstNotNullOfOrNull { mapping[it] }
            ?: traversal.take(cursor).asReversed().firstNotNullOfOrNull { mapping[it] }
            ?: 0
        val track = available[restoredIndex].second
        val position = if (available[restoredIndex].first != savedIndex || saved.index != savedIndex) 0L
            else saved.positionMs.coerceAtLeast(0L).let { if (track.durationMs > 0) it.coerceAtMost(track.durationMs - 1) else it }
        return PlaybackRestorePlan(available.map { it.second }, restoredIndex, position,
            order?.mapNotNull { mapping[it] })
    }
}

/** Main-thread arbitration: a newer selection or explicit resume supersedes a passive
 * restore. A passive restore (even a partial one) never replaces the saved checkpoint
 * until a deliberate transport interaction or a new queue has been applied.
 */
internal class PlaybackRestoreGate {
    private enum class Phase { STARTUP, EXPLICIT, SELECTION, READY, CLOSED }
    private var phase = Phase.STARTUP
    private var generation = 0L
    private var writable = false
    private var writableBeforeSelection = false
    val startupToken: Long = 0L
    val canCheckpoint: Boolean get() = phase == Phase.READY && writable
    val selectionPending: Boolean get() = phase == Phase.SELECTION
    val explicitPending: Boolean get() = phase == Phase.EXPLICIT
    val token: Long get() = generation

    fun beginExplicitResume(): Long? {
        if (phase == Phase.SELECTION || phase == Phase.CLOSED) return null
        phase = Phase.EXPLICIT
        writable = false
        return ++generation
    }

    fun canRestore(token: Long, playerEmpty: Boolean): Boolean =
        playerEmpty && token == generation && (phase == Phase.STARTUP || phase == Phase.EXPLICIT)

    fun finishRestore(token: Long, explicit: Boolean): Boolean {
        if (token != generation || phase != if (explicit) Phase.EXPLICIT else Phase.STARTUP) return false
        phase = Phase.READY
        writable = explicit
        return true
    }

    fun beginSelection(): Long {
        if (phase != Phase.SELECTION) writableBeforeSelection = writable
        phase = Phase.SELECTION
        writable = false
        return ++generation
    }

    fun isSelection(token: Long): Boolean = phase == Phase.SELECTION && token == generation

    fun finishSelection(token: Long, applied: Boolean): Boolean {
        if (!isSelection(token)) return false
        phase = Phase.READY
        writable = applied || writableBeforeSelection
        return true
    }

    fun transportChanged() {
        if (phase == Phase.READY) writable = true
    }

    fun close() {
        phase = Phase.CLOSED
        generation++
        writable = false
    }
}
