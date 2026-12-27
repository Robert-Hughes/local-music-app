package uk.rob.localmusic

import java.util.Locale

/** Index metadata from the existing selected SAF tree; never infer document IDs from paths. */
data class PlaylistArt(val path: String, val uri: String, val modified: Long, val size: Long) {
    val cacheKey: String get() = uri + "|" + modified + "|" + size
}

internal object PlaylistArtworkMatcher {
    private val extensions = listOf("png", "jpg", "jpeg")
    fun isImage(path: String) = path.substringAfterLast('.', "").lowercase(Locale.ROOT) in extensions

    /** Exact directory and case-insensitive base name, ranked by extension, then exact name/URI. */
    fun find(playlistPath: String, candidates: List<PlaylistArt>): PlaylistArt? {
        val filename = playlistPath.substringAfterLast('/')
        if(filename.substringAfterLast('.', "").lowercase(Locale.ROOT) !in listOf("m3u", "m3u8")) return null
        val parent = playlistPath.substringBeforeLast('/', "")
        val base = filename.substringBeforeLast('.')
        return candidates.asSequence().filter {
            it.path.substringBeforeLast('/', "") == parent && isImage(it.path) &&
                it.path.substringAfterLast('/').substringBeforeLast('.').equals(base, ignoreCase = true)
        }.minWithOrNull(compareBy<PlaylistArt> {
            extensions.indexOf(it.path.substringAfterLast('.').lowercase(Locale.ROOT))
        }.thenBy { it.path }.thenBy { it.uri })
    }
}
