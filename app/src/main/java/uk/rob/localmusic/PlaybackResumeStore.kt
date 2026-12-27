package uk.rob.localmusic

import android.content.Context
import org.json.JSONArray

/** Existing preference keys are retained for upgrades from older versions. */
internal object PlaybackResumeStore {
    private fun prefs(context: Context) = context.getSharedPreferences("playback_resume", Context.MODE_PRIVATE)

    fun read(context: Context): PlaybackCheckpoint? = runCatching {
        val prefs = prefs(context)
        val json = JSONArray(prefs.getString("queue", "[]") ?: "[]")
        val queue = List(json.length()) { json.getString(it) }
        if (queue.isEmpty() || queue.any { it.isBlank() }) return null
        val order = runCatching {
            val array = JSONArray(prefs.getString("shuffle_order", "[]") ?: "[]")
            List(array.length()) { array.getInt(it) }
        }.getOrNull()
        PlaybackCheckpoint(queue,prefs.getInt("index",0),prefs.getLong("position",0),
            prefs.getString("queue_title",null),prefs.getBoolean("shuffle",false),
            prefs.getInt("repeat",0).coerceIn(0,2),PlaybackRestoration.validOrder(order,queue.size))
    }.getOrNull()

    /** One preference transaction, avoiding repeated serialization of unchanged large queues. */
    fun write(context: Context, state: PlaybackCheckpoint, previous: PlaybackCheckpoint?) {
        val edit = prefs(context).edit()
        if (state.queue != previous?.queue) edit.putString("queue",JSONArray(state.queue).toString())
        if (state.shuffleOrder != previous?.shuffleOrder || previous == null) {
            val order = state.shuffleOrder
            if (order == null) edit.remove("shuffle_order")
            else edit.putString("shuffle_order",JSONArray(order).toString())
        }
        edit.putInt("index",state.index).putLong("position",state.positionMs)
            .putBoolean("shuffle",state.shuffled).putInt("repeat",state.repeatMode)
            .putString("queue_title",state.title).apply()
    }
}
