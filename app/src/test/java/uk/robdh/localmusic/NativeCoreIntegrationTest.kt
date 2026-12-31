package uk.robdh.localmusic

import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import org.junit.Assert.*
import org.junit.Test

class NativeCoreIntegrationTest {
    private fun synthetic(size:Int)=List(size){i->
        Track("Artist ${i%20}/Album ${i%40}/Synthetic ${i}.flac","mock:${i}",
            linkedMapOf("TITLE" to listOf("Synthetic track ${i}"),"ARTIST" to listOf("Group ${i%10}"),
                "ALBUM" to listOf("Album ${i%40}"),"GENRE" to listOf("Classical","Instrumental"),
                "RATING" to listOf("3"),"ADDED" to listOf("2026-01-01"),
                "CUSTOM" to List(8){"tag ${it} synthetic-value-${i}"}),
            123456L)
    }
    private fun ms(nanos:Long)=nanos/1_000_000.0
    private fun median(times:List<Long>)=ms(times.sorted()[times.size/2])

    @Test fun nativeId3ReadsCustomTextThroughJni() {
        val body=byteArrayOf(3)+"videos".toByteArray()+byteArrayOf(0)+"[]".toByteArray()
        val frame="TXXX".toByteArray()+byteArrayOf(0,0,0,body.size.toByte(),0,0)+body
        val bytes="ID3".toByteArray()+byteArrayOf(4,0,0,0,0,0,frame.size.toByte())+frame
        assertEquals(listOf("[]"),NativeCore.readId3(ByteArrayInputStream(bytes))["VIDEOS"])
    }

    @Test fun nativeOpusReadsTagsAndDurationThroughJni() {
        fun le(value:Long,bytes:Int)=ByteArray(bytes){i -> ((value shr (i*8)) and 255).toByte()}
        fun text(value:String)=le(value.toByteArray().size.toLong(),4)+value.toByteArray()
        fun page(sequence:Int,flags:Int,granule:Long,body:ByteArray):ByteArray {
            require(body.size<255)
            return "OggS".toByteArray()+byteArrayOf(0,flags.toByte())+le(granule,8)+le(1,4)+
                le(sequence.toLong(),4)+ByteArray(4)+byteArrayOf(1,body.size.toByte())+body
        }
        val head="OpusHead".toByteArray()+byteArrayOf(1,2)+le(312,2)+le(48000,4)+ByteArray(3)
        val tags="OpusTags".toByteArray()+text("test")+le(3,4)+text("TITLE=Fixture")+text("RATING=3")+text("VIDEOS=[]")
        val bytes=page(0,2,0,head)+page(1,0,0,tags)+page(2,4,96312,byteArrayOf(1,2))
        val (metadata,duration)=LibraryCore.readOpus(ByteArrayInputStream(bytes))
        assertEquals(listOf("Fixture"),metadata["TITLE"])
        assertEquals(listOf("3"),metadata["RATING"])
        assertEquals(listOf("[]"),metadata["VIDEOS"])
        assertEquals(2000L,duration)
    }

    @Test fun cachedNativeSearchMatchesLegacyFilterAndMeasuresHotQueries() {
        val tracks=synthetic(1500)
        NativeCore.clearSearchIndexes()
        fun legacy(q:String)=tracks.filter{t->
            listOf(t.title,t.artist,t.album,t.path).plus(t.tags.values.flatten()).any{it.contains(q,true)}
        }
        val query="Group 7"
        val expected=legacy(query)
        var start=System.nanoTime()
        assertEquals(expected,NativeCore.phoneFilter(tracks,query,true,false))
        val cold=System.nanoTime()-start
        val native=mutableListOf<Long>();val before=mutableListOf<Long>()
        repeat(30){i->
            val q="Group ${i%10}"
            start=System.nanoTime();val old=legacy(q);before+=System.nanoTime()-start
            start=System.nanoTime();val actual=NativeCore.phoneFilter(tracks,q,true,false);native+=System.nanoTime()-start
            assertEquals(old,actual)
        }
        println("JNI performance 1500 tracks: index+first query ${ms(cold)} ms, warm median ${median(native)} ms, legacy Kotlin median ${median(before)} ms")
        NativeCore.clearSearchIndexes()
    }

    @Test fun snapshotAndCheckpointRoundTripLargeSyntheticLibrary() {
        val tracks=synthetic(1500)
        val list=MusicList("Main",tracks.asReversed()+tracks.first())
        val snap=Snapshot(tracks,listOf(list),emptyList())
        var start=System.nanoTime()
        val bytes=ByteArrayOutputStream().also{SnapshotStore.write(it,"synthetic:root",snap)}.toByteArray()
        val encode=System.nanoTime()-start
        start=System.nanoTime()
        val decoded=SnapshotStore.read(ByteArrayInputStream(bytes),"synthetic:root")
        val decode=System.nanoTime()-start
        assertEquals(snap,decoded)
        assertSame(decoded.tracks[1499],decoded.lists[0].tracks[0])
        val saved=PlaybackCheckpoint(list.tracks.map(Track::uri),721,54_321,"Main",true,2,
            PlaybackRestoration.shuffleOrder(list.tracks.size,721,42))
        start=System.nanoTime()
        val plan=PlaybackRestoration.resolve(saved,decoded.tracks)!!
        val restore=System.nanoTime()-start
        assertEquals(list.tracks,plan.tracks);assertEquals(721,plan.index)
        assertEquals(54_321L,plan.positionMs);assertEquals(saved.shuffleOrder,plan.shuffleOrder)
        println("JNI snapshot 1500 tracks: ${bytes.size} bytes, encode ${ms(encode)} ms, decode ${ms(decode)} ms, resolve ${ms(restore)} ms")
    }

    @Test fun portableQueueRequiresMatchingRootAndPreservesDuplicateIndex() {
        val old=synthetic(3)
        val ids=listOf(old[2].uri,old[0].uri,old[2].uri)
        val portable=NativeCore.portableQueue(ids,old)!!
        val saved=PlaybackCheckpoint(ids,2,3456,"Main",false,0,stableQueue=portable,libraryRoot="old-root")
        val moved=old.map{it.copy(uri="new:"+it.uri)}
        val plan=PlaybackRestoration.resolve(saved,moved,"old-root")!!
        assertEquals(listOf(moved[2],moved[0],moved[2]),plan.tracks)
        assertEquals(2,plan.index);assertEquals(3456L,plan.positionMs)
        assertNull(PlaybackRestoration.resolve(saved,moved,"other-root"))
    }

    @Test fun sharedShufflePermutationAndPreviousAction() {
        val order=PlaybackRestoration.shuffleOrder(981,721,123)
        assertEquals(721,order.first())
        assertEquals((0 until 981).toList(),order.sorted())
        assertEquals(order,PlaybackRestoration.shuffleOrder(981,721,123))
        assertEquals(CorePreviousAction(1,0,false),PlaybackRestoration.previousAction(1,2,8000,3000,false))
        assertEquals(CorePreviousAction(2,0,true),PlaybackRestoration.previousAction(1,2,1000,3000,false))
    }
}
