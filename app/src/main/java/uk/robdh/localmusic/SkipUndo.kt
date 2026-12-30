package uk.robdh.localmusic

import com.google.gson.JsonElement

/** Adapter for the pure, one-step skip-undo policy in the Rust core. */
internal class SkipUndo {
    private var state:JsonElement?=null
    private fun action(name:String,vararg fields:Pair<String,Any?>):CoreSkipResult {
        val result=NativeCore.call<CoreSkipResult>("skip_undo","state" to state,
            "event" to (mapOf("action" to name)+fields))
        state=result.state
        return result
    }
    fun didSkipNext(from:Int,to:Int,positionMs:Long){action("next","from" to from,"to" to to,"positionMs" to positionMs)}
    fun previousPosition(current:Int,previous:Int,navigates:Boolean):Long? =
        action("previous","current" to current,"previous" to previous,"navigates" to navigates).positionMs
    fun invalidate(){action("invalidate")}
}
