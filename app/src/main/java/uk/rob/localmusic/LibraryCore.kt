package uk.rob.localmusic

import java.io.InputStream
import java.io.DataInputStream
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.Locale

typealias Tags = Map<String,List<String>>

data class Track(val path: String, val uri: String, val tags: Tags, val durationMs: Long = 0) {
    fun tag(key: String) = tags[key.uppercase(Locale.ROOT)]?.firstOrNull().orEmpty()
    val title get() = tag("TITLE").ifBlank { path.substringAfterLast('/').substringBeforeLast('.') }
    val artist get() = tag("ARTIST").ifBlank { "Unknown artist" }
    val album get() = tag("ALBUM").ifBlank { "Unknown album" }
    val rating get() = tag("RATING").toIntOrNull()
    val added get() = tag("ADDED")
    val christmas get() = tags["SEASON"].orEmpty().any { it.equals("Christmas", true) }
    val seasonalOnly get() = tags["SEASONAL_ONLY"].orEmpty().any { it.trim() == "1" }
}
data class MusicList(val name: String, val tracks: List<Track>, val missing: List<String> = emptyList())

object LibraryCore {
    // FLAC metadata only; never decode or rewrite the audio stream.
    fun readFlac(stream: InputStream): Pair<Tags, Long> {
        val input = DataInputStream(stream)
        val signature = ByteArray(4); input.readFully(signature)
        require(signature.contentEquals(byteArrayOf(102,76,97,67))) { "Not native FLAC" }
        val tags = linkedMapOf<String,MutableList<String>>()
        var duration = 0L
        do {
            val header = input.readUnsignedByte()
            val type = header and 127
            val length = (input.readUnsignedByte() shl 16) or (input.readUnsignedByte() shl 8) or input.readUnsignedByte()
            if (type == 0 || type == 4) {
                require(length <= 8 * 1024 * 1024) { "Oversized metadata" }
                val bytes = ByteArray(length); input.readFully(bytes)
                if (type == 0 && length >= 18) {
                    val bits = ByteBuffer.wrap(bytes,10,8).long
                    val rate = (bits ushr 44).toLong()
                    val samples = bits and 0xFFFFFFFFFL
                    if (rate > 0) duration = samples * 1000 / rate
                }
                if (type == 4) {
                    val b = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN)
                    fun string(): String {
                        val size = b.int
                        require(size >= 0 && size <= b.remaining()) { "Invalid comment" }
                        val s = ByteArray(size); b.get(s); return s.toString(Charsets.UTF_8)
                    }
                    string() // vendor
                    val count = b.int
                    require(count in 0..100_000)
                    repeat(count) {
                        val comment = string()
                        val equality = comment.indexOf('=')
                        if(equality > 0) tags.getOrPut(comment.substring(0,equality).uppercase(Locale.ROOT)) { mutableListOf() }.add(comment.substring(equality+1))
                    }
                }
            } else {
                var remaining = length.toLong()
                while (remaining > 0) {
                    val skipped = input.skip(remaining)
                    if (skipped == 0L) { input.readUnsignedByte(); remaining-- } else remaining -= skipped
                }
            }
        } while (header and 128 == 0)
        return tags to duration
    }

    private fun normalized(path: String): String {
        val result = mutableListOf<String>()
        path.replace('\\','/').split('/').forEach {
            when(it) { "", "." -> {}; ".." -> if(result.isNotEmpty()) result.removeAt(result.lastIndex); else -> result.add(it) }
        }
        return result.joinToString("/")
    }

    fun playlist(name: String, location: String, content: String, tracks: List<Track>): MusicList {
        val index = tracks.groupBy { normalized(it.path).lowercase(Locale.ROOT) }
        val parent = location.replace('\\','/').substringBeforeLast('/', "")
        val resolved = mutableListOf<Track>(); val missing = mutableListOf<String>()
        content.removePrefix("\uFEFF").lineSequence().map { it.trim() }.filter { it.isNotBlank() && !it.startsWith("#") }.forEach { raw ->
            val p = raw.removeSurrounding("\"").replace('\\','/')
            val direct = normalized(if(parent.isNotEmpty() && !p.startsWith("/") && !p.contains(":/")) "$parent/$p" else p).lowercase(Locale.ROOT)
            // Prefer exact relative path. Fallback to unique full suffix (portable legacy paths).
            val full = normalized(p).lowercase(Locale.ROOT)
            val match = index[direct]?.singleOrNull() ?: index[full]?.singleOrNull()
                ?: index.entries.filter { (key, _) -> full.endsWith("/$key") }.flatMap { it.value }.singleOrNull()
            if(match != null) resolved.add(match) else missing.add(raw)
        }
        return MusicList(name,resolved,missing)
    }

    // Keep built-in navigation stable even while the library is loading.
    fun playlistNames(lists: List<MusicList>): List<String> {
        val builtIn = listOf("Main", "All", "Christmas")
        val names = builtIn.map { name -> lists.firstOrNull { it.name.equals(name,true) }?.name ?: name }
        val extra = lists.map { it.name }.filter { n ->
            builtIn.none { it.equals(n,true) }
        }.distinctBy { it.lowercase(Locale.ROOT) }.sortedBy { it.lowercase(Locale.ROOT) }
        return names + extra
    }

    // Fast scrolling is proportional to the existing order, not alphabetical sections.
    fun fastScrollIndex(size:Int,fraction:Float):Int =
        if(size<=0)-1 else kotlin.math.round(fraction.coerceIn(0f,1f)*(size-1)).toInt()
    fun scrollLetter(title:String):String =
        title.trimStart().firstOrNull()?.let{if(it.isLetter())it.toString().uppercase(Locale.ROOT) else "#"}?:"#"

    fun generated(tracks: List<Track>): List<MusicList> {
        val rated = tracks.filter { (it.rating ?: -1) >= 3 }.sortedWith(compareByDescending<Track> { it.added }.thenBy { it.path.lowercase(Locale.ROOT) })
        return listOf(MusicList("Main",rated.filterNot { it.seasonalOnly }),MusicList("Christmas",rated.filter { it.christmas }), MusicList("All",rated))
    }
}
