package uk.robdh.localmusic

import org.junit.Assert.*
import org.junit.Test

class QueueWindowTest {
    @Test fun startsNearCurrentInLargeQueue() {
        val order = (0 until 1000).toList()
        val start = QueueWindow.initial(order, 543, 40)
        assertEquals(542, start)
        assertEquals(40, QueueWindow.page(order, start, 40).size)
        assertTrue(543 in QueueWindow.page(order, start, 40))
    }
    @Test fun keepsActualShuffledOrderAndIndices() {
        val order = listOf(9, 2, 4, 1, 0, 8, 7, 3, 5, 6)
        val start = QueueWindow.initial(order, 8, 4)
        assertEquals(listOf(0, 8, 7, 3), QueueWindow.page(order, start, 4))
    }
    @Test fun handlesEmptyAndEndOfQueue() {
        assertEquals(0, QueueWindow.initial(emptyList(), -1, 40))
        assertTrue(QueueWindow.page(emptyList(), 0, 40).isEmpty())
        val order = (0 until 50).toList()
        assertEquals(48, QueueWindow.initial(order, 49, 40))
        assertEquals(49, QueueWindow.page(order, 48, 40).last())
    }
}