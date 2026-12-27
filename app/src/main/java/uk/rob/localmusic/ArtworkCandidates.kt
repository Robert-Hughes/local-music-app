package uk.rob.localmusic

import java.util.Locale

/**
 * The ExternalStorageProvider's document IDs are volume:relative/path.
 * Keep this path arithmetic isolated from SAF and reject any path outside the selected tree.
 * Other providers may use opaque document IDs and must not be inferred from filenames.
 */
internal object ArtworkCandidates {
    private data class Path(val volume: String, val segments: List<String>) {
        fun id() = volume + ":" + segments.joinToString("/")
    }

    private fun path(id: String): Path? {
        val separator = id.indexOf(':')
        if (separator <= 0) return null
        val volume = id.substring(0, separator)
        if (volume.contains('/')) return null
        val relative = id.substring(separator + 1)
        val segments = if (relative.isEmpty()) emptyList() else relative.split('/')
        if (segments.any { it.isEmpty() || it == "." || it == ".." }) return null
        return Path(volume, segments)
    }

    private fun Path.isWithin(root: Path) =
        volume == root.volume && segments.size >= root.segments.size &&
            segments.take(root.segments.size) == root.segments

    private val discFolder = Regex("(?i)(?:(?:cd|disc|disk)[ _-]*)?[0-9]+")

    /** Return nearest directory first, with an album-parent fallback for numeric/CD folders only. */
    fun directories(rootId: String, trackId: String): List<String> {
        val root = path(rootId) ?: return emptyList()
        val track = path(trackId) ?: return emptyList()
        if (!track.isWithin(root) || track.segments.size <= root.segments.size) return emptyList()
        val folder = track.copy(segments = track.segments.dropLast(1))
        val result = mutableListOf(folder.id())
        if (folder.segments.lastOrNull()?.matches(discFolder) == true) {
            val parent = folder.copy(segments = folder.segments.dropLast(1))
            if (parent.isWithin(root)) result += parent.id()
        }
        return result
    }

    /** A queried child must be a direct descendant of exactly this directory. */
    fun isDirectChild(directoryId: String, childId: String): Boolean {
        val directory = path(directoryId) ?: return false
        val child = path(childId) ?: return false
        return child.isWithin(directory) && child.segments.size == directory.segments.size + 1
    }

    private val names = listOf("cover.jpg", "cover.png", "cover.jpeg", "folder.jpg", "folder.png", "folder.jpeg")
    fun rank(name: String): Int? = names.indexOf(name.lowercase(Locale.ROOT)).takeIf { it >= 0 }
}
