package uk.robdh.localmusic

/** Index metadata from the selected SAF tree; never infer document IDs from paths. */
data class PlaylistArt(val path:String,val uri:String,val modified:Long,val size:Long) {
    val cacheKey:String get()=NativeCore.call("artwork_revision","art" to this)
}

internal object PlaylistArtworkMatcher {
    fun isImage(path:String):Boolean=NativeCore.call("is_image","path" to path)

    fun findMono(playlistPath:String,candidates:List<PlaylistArt>):PlaylistArt? =
        NativeCore.call<Int?>("playlist_mono_art","path" to playlistPath,"candidates" to candidates)?.let(candidates::get)
    fun find(playlistPath:String,candidates:List<PlaylistArt>):PlaylistArt? =
        NativeCore.call<Int?>("playlist_art","path" to playlistPath,"candidates" to candidates)?.let(candidates::get)
}
