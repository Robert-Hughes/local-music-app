package uk.robdh.localmusic

import org.junit.Assert.*
import org.junit.Test

class ArtworkCandidatesTest {
    @Test fun nearestFolderBeforeAlbumParent() {
        assertEquals(
            listOf("primary:Music/OneSync/Artist/Album/1", "primary:Music/OneSync/Artist/Album"),
            ArtworkCandidates.directories("primary:Music", "primary:Music/OneSync/Artist/Album/1/Song.flac")
        )
        assertEquals(
            listOf("primary:Music/Album/CD 02", "primary:Music/Album"),
            ArtworkCandidates.directories("primary:Music", "primary:Music/Album/CD 02/song.mp3")
        )
        assertEquals(listOf("primary:Music/Artist/Album"),
            ArtworkCandidates.directories("primary:Music", "primary:Music/Artist/Album/song.flac"))
    }

    @Test fun candidateNamesAreExactCaseInsensitiveAndRanked() {
        val found = listOf("folder.jpeg", "COVER.PNG", "Folder.JPG", "cover.jpg", "cover 2.jpg", "cover.gif", "front.png")
            .mapNotNull { name -> ArtworkCandidates.rank(name)?.let { it to name } }
            .sortedBy { it.first }.map { it.second }
        assertEquals(listOf("cover.jpg", "COVER.PNG", "Folder.JPG", "folder.jpeg"), found)
    }

    @Test fun neverWalksOutsideSelectedTree() {
        assertEquals(listOf("primary:Music/Album/1"),
            ArtworkCandidates.directories("primary:Music/Album/1", "primary:Music/Album/1/song.flac"))
        assertTrue(ArtworkCandidates.directories("primary:Music", "primary:MusicExtra/song.flac").isEmpty())
        assertTrue(ArtworkCandidates.directories("primary:Music", "secondary:Music/song.flac").isEmpty())
        assertTrue(ArtworkCandidates.directories("primary:Music", "primary:Music/../Other/song.flac").isEmpty())
        assertTrue(ArtworkCandidates.directories("opaque-root", "opaque-track").isEmpty())
        assertEquals(listOf("primary:"), ArtworkCandidates.directories("primary:", "primary:song.flac"))
    }

    @Test fun onlyDirectChildrenAreAllowed() {
        assertTrue(ArtworkCandidates.isDirectChild("primary:Music/Album", "primary:Music/Album/Cover.JPG"))
        assertFalse(ArtworkCandidates.isDirectChild("primary:Music/Album", "primary:Music/Album/CD1/cover.jpg"))
        assertFalse(ArtworkCandidates.isDirectChild("primary:Music/Album", "primary:Music/AlbumOther/cover.jpg"))
        assertFalse(ArtworkCandidates.isDirectChild("primary:Music/Album", "primary:Music/Album/../cover.jpg"))
    }
}
