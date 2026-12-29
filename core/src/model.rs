use serde::{Deserialize, Serialize};
use std::collections::BTreeMap;

pub type Tags = BTreeMap<String, Vec<String>>;

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Track {
    /// Path relative to the user-selected library root, using '/' separators.
    pub path: String,
    /// Opaque adapter locator. Never dereferenced by the pure core.
    pub uri: String,
    #[serde(default)]
    pub tags: Tags,
    #[serde(default)]
    pub duration_ms: i64,
}
impl Track {
    pub fn tag(&self, key: &str) -> &str {
        self.tags
            .get(key)
            .and_then(|v| v.first())
            .map(String::as_str)
            .unwrap_or_default()
    }
    pub fn title(&self) -> &str {
        let title = self.tag("TITLE");
        if !title.trim().is_empty() {
            return title;
        }
        let name = self.path.rsplit('/').next().unwrap_or(&self.path);
        name.rsplit_once('.').map(|(base, _)| base).unwrap_or(name)
    }
    pub fn artist(&self) -> &str {
        match self.tag("ARTIST") {
            s if s.trim().is_empty() => "Unknown artist",
            s => s,
        }
    }
    pub fn album(&self) -> &str {
        match self.tag("ALBUM") {
            s if s.trim().is_empty() => "Unknown album",
            s => s,
        }
    }
    pub fn rating(&self) -> Option<i32> {
        self.tag("RATING").parse().ok()
    }
    pub fn added(&self) -> &str {
        self.tag("ADDED")
    }
    pub fn christmas(&self) -> bool {
        self.tags
            .get("SEASON")
            .is_some_and(|v| v.iter().any(|s| s.eq_ignore_ascii_case("Christmas")))
    }
    pub fn seasonal_only(&self) -> bool {
        self.tags
            .get("SEASONAL_ONLY")
            .is_some_and(|v| v.iter().any(|s| s.trim() == "1"))
    }
}
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PlaylistArt {
    pub path: String,
    pub uri: String,
    pub modified: i64,
    pub size: i64,
}
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Playlist {
    pub name: String,
    /// Indices into Snapshot.tracks. Duplicates and order are intentional.
    pub members: Vec<usize>,
    #[serde(default)]
    pub missing: Vec<String>,
    #[serde(default)]
    pub artwork: Option<PlaylistArt>,
    #[serde(default)]
    pub mono_artwork: Option<PlaylistArt>,
}
impl Playlist {
    pub fn new(name: impl Into<String>, members: Vec<usize>) -> Self {
        Self {
            name: name.into(),
            members,
            missing: vec![],
            artwork: None,
            mono_artwork: None,
        }
    }
}
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Snapshot {
    pub tracks: Vec<Track>,
    pub lists: Vec<Playlist>,
    #[serde(default)]
    pub errors: Vec<String>,
}
