package uk.robdh.localmusic

import java.io.InputStream
import java.io.OutputStream
import java.io.ByteArrayOutputStream

/** Existing v1/v2 cache format is implemented in the shared Rust core. */
object SnapshotStore {
    private const val MAX_BYTES=128*1024*1024
    fun write(stream:OutputStream,root:String,snapshot:Snapshot) {
        val indices=snapshot.tracks.mapIndexed{index,track->track.uri to index}.toMap()
        val dto=CoreSnapshot(snapshot.tracks,snapshot.lists.map{list->
            CorePlaylist(list.name,list.tracks.map{indices.getValue(it.uri)},list.missing,list.artwork,list.monoArtwork)
        },snapshot.errors)
        stream.write(NativeCore.encodeSnapshot(root,dto))
        stream.flush()
    }
    fun read(stream:InputStream,root:String):Snapshot {
        val bytes=ByteArrayOutputStream()
        val buffer=ByteArray(8192)
        while(true){
            val n=stream.read(buffer)
            if(n<0)break
            if(n==0){val b=stream.read();if(b<0)break;require(bytes.size()<MAX_BYTES);bytes.write(b)}
            else{require(n<=MAX_BYTES-bytes.size()){"Oversized snapshot"};bytes.write(buffer,0,n)}
        }
        val dto=NativeCore.decodeSnapshot(root,bytes.toByteArray())
        return Snapshot(dto.tracks,dto.lists.map{it.toMusicList(dto.tracks)},dto.errors)
    }
}
