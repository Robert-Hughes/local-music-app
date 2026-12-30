package uk.robdh.localmusic

import org.junit.Assert.*
import org.junit.Test

class PlaybackRestorationTest {
    private fun track(id:String,duration:Long=120_000)=Track("$id.flac",id,emptyMap(),duration)
    private fun checkpoint(queue:List<String>,index:Int=0,position:Long=54_321,order:List<Int>?=null)=
        PlaybackCheckpoint(queue,index,position,"Captured list",order!=null,2,order)

    @Test fun preservesExactQueueDuplicatesIndexAndShuffleTraversal() {
        val saved=checkpoint(listOf("a","b","a","c"),2,order=listOf(2,1,3,0))
        val plan=PlaybackRestoration.resolve(saved,listOf(track("c"),track("a"),track("b"),track("new")))!!
        assertEquals(saved.queue,plan.tracks.map { it.uri })
        assertEquals(2,plan.index)
        assertEquals(54_321L,plan.positionMs)
        assertEquals(saved.shuffleOrder,plan.shuffleOrder)
        assertEquals("Captured list",saved.title)
        assertEquals(2,saved.repeatMode)
    }

    @Test fun remapsIndexAndShuffleWhenSomeOtherTrackDisappears() {
        val saved=checkpoint(listOf("a","missing","b","c"),2,order=listOf(2,1,3,0))
        val plan=PlaybackRestoration.resolve(saved,listOf(track("a"),track("b"),track("c")))!!
        assertEquals(listOf("a","b","c"),plan.tracks.map { it.uri })
        assertEquals(1,plan.index)
        assertEquals(54_321L,plan.positionMs)
        assertEquals(listOf(1,2,0),plan.shuffleOrder)
    }

    @Test fun missingCurrentUsesNextSurvivingTraversalItemAtStart() {
        val saved=checkpoint(listOf("a","missing","b","c"),1,order=listOf(0,1,3,2))
        val plan=PlaybackRestoration.resolve(saved,listOf(track("a"),track("b"),track("c")))!!
        assertEquals("c",plan.tracks[plan.index].uri)
        assertEquals(0L,plan.positionMs)
    }

    @Test fun missingLastFallsBackToPriorAndNoAvailableItemsReturnsNull() {
        val saved=checkpoint(listOf("a","b","missing"),2)
        val plan=PlaybackRestoration.resolve(saved,listOf(track("a"),track("b")))!!
        assertEquals("b",plan.tracks[plan.index].uri)
        assertEquals(0L,plan.positionMs)
        assertNull(PlaybackRestoration.resolve(saved,emptyList()))
    }

    @Test fun corruptOrderAndOutOfRangePositionAreSafe() {
        val saved=checkpoint(listOf("a","b"),0,position=500_000,order=listOf(0,0))
        val plan=PlaybackRestoration.resolve(saved,listOf(track("a",1000),track("b")))!!
        assertEquals(999L,plan.positionMs)
        assertNull(plan.shuffleOrder)
        assertEquals(0L,PlaybackRestoration.resolve(saved.copy(index=-10),listOf(track("a"),track("b")))!!.positionMs)
    }

    @Test fun startupIsReadOnlyUntilActualTransportInteraction() {
        val gate=PlaybackRestoreGate()
        assertTrue(gate.canRestore(gate.startupToken,true))
        assertFalse(gate.canRestore(gate.startupToken,false))
        assertFalse(gate.canCheckpoint)
        gate.finishRestore(gate.startupToken,false)
        assertFalse(gate.canCheckpoint) // even a partial restored queue doesn't overwrite saved full state
        gate.transportChanged()
        assertTrue(gate.canCheckpoint)
    }

    @Test fun newQueueSupersedesSlowStartupAndBlocksCheckpointUntilApplied() {
        val gate=PlaybackRestoreGate()
        val user=gate.beginSelection()
        assertFalse(gate.canRestore(gate.startupToken,true))
        assertFalse(gate.finishRestore(gate.startupToken,false))
        assertFalse(gate.canCheckpoint)
        gate.transportChanged()
        assertFalse(gate.canCheckpoint)
        assertTrue(gate.finishSelection(user,true))
        assertTrue(gate.canCheckpoint)
    }

    @Test fun explicitResumeWinsStartupButCannotReplaceNewerSelection() {
        val gate=PlaybackRestoreGate()
        val explicit=gate.beginExplicitResume()!!
        assertFalse(gate.canRestore(gate.startupToken,true))
        assertTrue(gate.canRestore(explicit,true))
        val user=gate.beginSelection()
        assertFalse(gate.canRestore(explicit,true))
        assertFalse(gate.finishRestore(explicit,true))
        assertNull(gate.beginExplicitResume())
        assertTrue(gate.finishSelection(user,true))
        assertTrue(gate.canCheckpoint)
    }

    @Test fun staleSelectionsCannotPublishAndFailedSelectionPreservesPassiveCheckpoint() {
        val gate=PlaybackRestoreGate()
        gate.finishRestore(gate.startupToken,false)
        val first=gate.beginSelection()
        val second=gate.beginSelection()
        assertFalse(gate.finishSelection(first,true))
        assertFalse(gate.canCheckpoint)
        assertTrue(gate.finishSelection(second,false))
        assertFalse(gate.canCheckpoint)
    }

    @Test fun explicitCompletionEnablesSavingAndServiceCloseInvalidatesPending() {
        val gate=PlaybackRestoreGate()
        val token=gate.beginExplicitResume()!!
        assertFalse(gate.canCheckpoint)
        assertTrue(gate.finishRestore(token,true))
        assertTrue(gate.canCheckpoint)
        gate.close()
        assertFalse(gate.canCheckpoint)
        assertFalse(gate.canRestore(token,true))
        assertNull(gate.beginExplicitResume())
    }
}
