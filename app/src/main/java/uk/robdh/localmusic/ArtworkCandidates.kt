package uk.robdh.localmusic

/** ExternalStorageProvider document ID arithmetic is checked by the shared core;
 * Android still owns SAF queries and permission validation. */
internal object ArtworkCandidates {
    fun directories(rootId:String,trackId:String):List<String> =
        NativeCore.call("artwork_directories","root" to rootId,"track" to trackId)

    fun isDirectChild(directoryId:String,childId:String):Boolean =
        NativeCore.call("direct_child","directory" to directoryId,"child" to childId)

    fun rank(name:String):Int?=NativeCore.call("artwork_rank","name" to name)
}
