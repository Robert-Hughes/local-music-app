package uk.rob.localmusic

import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.InputStream
import java.io.OutputStream

/** Versioned, root-scoped snapshot. Only metadata and ordered playlist references are stored. */
object SnapshotStore {
    private const val VERSION = 2
    private const val MAX_ITEMS = 1_000_000
    private const val MAX_STRING = 16 * 1024 * 1024

    fun write(stream: OutputStream, root: String, snapshot: Snapshot) {
        val out = DataOutputStream(stream)
        fun string(value: String) {
            val bytes = value.toByteArray(Charsets.UTF_8)
            require(bytes.size <= MAX_STRING)
            out.writeInt(bytes.size); out.write(bytes)
        }
        fun count(n: Int) { require(n in 0..MAX_ITEMS); out.writeInt(n) }
        fun strings(values: List<String>) { count(values.size); values.forEach(::string) }
        out.writeInt(VERSION); string(root)
        count(snapshot.tracks.size)
        snapshot.tracks.forEach { track ->
            string(track.path); string(track.uri); out.writeLong(track.durationMs)
            count(track.tags.size)
            track.tags.forEach { (key, values) -> string(key); strings(values) }
        }
        val indices = snapshot.tracks.mapIndexed { index, track -> track.uri to index }.toMap()
        count(snapshot.lists.size)
        snapshot.lists.forEach { list ->
            string(list.name); count(list.tracks.size)
            list.tracks.forEach { out.writeInt(indices.getValue(it.uri)) }
            strings(list.missing)
            out.writeBoolean(list.artwork!=null)
            list.artwork?.let { art -> string(art.path); string(art.uri); out.writeLong(art.modified); out.writeLong(art.size) }
        }
        strings(snapshot.errors)
        out.flush()
    }

    fun read(stream: InputStream, root: String): Snapshot {
        val input = DataInputStream(stream)
        fun count(): Int = input.readInt().also { require(it in 0..MAX_ITEMS) }
        fun string(): String {
            val size = input.readInt()
            require(size in 0..MAX_STRING)
            return ByteArray(size).also(input::readFully).toString(Charsets.UTF_8)
        }
        fun strings(): List<String> = List(count()) { string() }
        val version=input.readInt()
        require(version in 1..VERSION)
        require(string() == root) { "Different library root" }
        val tracks = List(count()) {
            val path = string(); val uri = string(); val duration = input.readLong()
            val tags = buildMap<String, List<String>> {
                repeat(count()) { val key = string(); put(key, strings()) }
            }
            Track(path, uri, tags, duration)
        }
        val lists = List(count()) {
            val name = string()
            val members = List(count()) { tracks[input.readInt()] }
            val missing=strings()
            val art=if(version>=2 && input.readBoolean()) PlaylistArt(string(),string(),input.readLong(),input.readLong()) else null
            MusicList(name, members, missing, art)
        }
        val snapshot = Snapshot(tracks, lists, strings())
        require(input.read() == -1) { "Unexpected snapshot data" }
        return snapshot
    }
}
