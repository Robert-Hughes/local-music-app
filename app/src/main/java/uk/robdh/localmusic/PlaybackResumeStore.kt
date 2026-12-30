package uk.robdh.localmusic

import android.content.Context
import org.json.JSONArray

/** Android preference I/O adapter. Existing keys are retained for upgrades;
 * normalization, resolution and transport semantics live in the Rust core.
 */
internal object PlaybackResumeStore {
    private fun prefs(context:Context)=context.getSharedPreferences("playback_resume",Context.MODE_PRIVATE)

    fun read(context:Context):PlaybackCheckpoint?=runCatching {
        val p=prefs(context)
        val json=JSONArray(p.getString("queue","[]") ?: "[]")
        val queue=List(json.length()){json.getString(it)}
        val order=runCatching {
            val array=JSONArray(p.getString("shuffle_order","[]") ?: "[]")
            List(array.length()){array.getInt(it)}
        }.getOrNull()
        val stable=runCatching {
            val array=JSONArray(p.getString("stable_queue","[]") ?: "[]")
            List(array.length()){array.getString(it)}
        }.getOrNull()
        PlaybackRestoration.normalize(PlaybackCheckpoint(queue,p.getInt("index",0),p.getLong("position",0),
            p.getString("queue_title",null),p.getBoolean("shuffle",false),p.getInt("repeat",0),order,
            stable,p.getString("library_root",null)))
    }.getOrNull()

    /** One preference transaction, avoiding serialization of unchanged large queues. */
    fun write(context:Context,state:PlaybackCheckpoint,previous:PlaybackCheckpoint?) {
        val edit=prefs(context).edit()
        if(state.queue!=previous?.queue)edit.putString("queue",JSONArray(state.queue).toString())
        if(state.shuffleOrder!=previous?.shuffleOrder || previous==null) {
            val order=state.shuffleOrder
            if(order==null)edit.remove("shuffle_order")
            else edit.putString("shuffle_order",JSONArray(order).toString())
        }
        if(state.stableQueue!=previous?.stableQueue || previous==null) {
            val stable=state.stableQueue
            if(stable==null)edit.remove("stable_queue")
            else edit.putString("stable_queue",JSONArray(stable).toString())
        }
        edit.putInt("index",state.index).putLong("position",state.positionMs)
            .putBoolean("shuffle",state.shuffled).putInt("repeat",state.repeatMode)
            .putString("queue_title",state.title).putString("library_root",state.libraryRoot).apply()
    }
}
