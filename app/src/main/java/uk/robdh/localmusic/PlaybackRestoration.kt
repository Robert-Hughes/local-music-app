package uk.robdh.localmusic

/** Transport state DTO. Existing SAF URI queue remains compatible with older preferences;
 * portable path IDs are additional, root-scoped relocation information. */
internal data class PlaybackCheckpoint(
    val queue: List<String>,
    val index: Int,
    val positionMs: Long,
    val title: String?,
    val shuffled: Boolean,
    val repeatMode: Int,
    val shuffleOrder: List<Int>? = null,
    val stableQueue: List<String>? = null,
    val libraryRoot: String? = null
)

internal data class PlaybackRestorePlan(
    val tracks: List<Track>,
    val index: Int,
    val positionMs: Long,
    val shuffleOrder: List<Int>?
)
private data class CoreRestorePlan(val members:List<Int>,val index:Int,val positionMs:Long,val shuffleOrder:List<Int>?)
internal data class CorePreviousAction(val index:Int,val positionMs:Long,val navigates:Boolean)

internal object PlaybackRestoration {
    fun validOrder(order:List<Int>?,count:Int):List<Int>? =
        NativeCore.call("valid_order","order" to order,"count" to count)

    fun normalize(saved:PlaybackCheckpoint):PlaybackCheckpoint? =
        NativeCore.call("checkpoint_normalize","saved" to saved)

    fun resolve(saved:PlaybackCheckpoint,library:List<Track>,root:String?=null):PlaybackRestorePlan? =
        NativeCore.call<CoreRestorePlan?>("checkpoint_resolve","saved" to saved,"tracks" to library.map{
            mapOf("path" to it.path,"uri" to it.uri,"durationMs" to it.durationMs)
        },"root" to root)?.let{PlaybackRestorePlan(it.members.map(library::get),it.index,it.positionMs,it.shuffleOrder)}

    fun shuffleOrder(count:Int,startIndex:Int?=null,seed:Long=System.nanoTime()):List<Int> =
        NativeCore.call("shuffle_order","count" to count,"seed" to seed,"startIndex" to startIndex)

    internal fun previousAction(current:Int,previous:Int?,positionMs:Long,maxRewindMs:Long,forcePrevious:Boolean):CorePreviousAction =
        NativeCore.call("previous_action","current" to current,"previous" to previous,"positionMs" to positionMs,
            "maxRewindMs" to maxRewindMs,"forcePrevious" to forcePrevious)
}

/** The core owns arbitration state. Keep all calls on the same player main thread. */
internal class PlaybackRestoreGate {
    private var status=NativeCore.call<CoreGateResult>("restore_gate","state" to null,"event" to mapOf("action" to "status"))
    val startupToken:Long=0
    val canCheckpoint:Boolean get()=status.canCheckpoint
    val selectionPending:Boolean get()=status.selectionPending
    val explicitPending:Boolean get()=status.explicitPending
    val token:Long get()=status.token

    private fun action(name:String,vararg fields:Pair<String,Any?>):CoreGateResult {
        status=NativeCore.call("restore_gate","state" to status.state,"event" to (mapOf("action" to name)+fields))
        return status
    }

    fun beginExplicitResume():Long?=action("beginExplicitResume").issuedToken
    fun canRestore(token:Long,playerEmpty:Boolean):Boolean =
        action("canRestore","token" to token,"playerEmpty" to playerEmpty).result==true
    fun finishRestore(token:Long,explicit:Boolean):Boolean =
        action("finishRestore","token" to token,"explicit" to explicit).result==true
    fun beginSelection():Long=action("beginSelection").issuedToken ?: -1L
    fun isSelection(token:Long):Boolean=action("isSelection","token" to token).result==true
    fun finishSelection(token:Long,applied:Boolean):Boolean =
        action("finishSelection","token" to token,"applied" to applied).result==true
    fun transportChanged(){action("transportChanged")}
    fun close(){action("close")}
}
