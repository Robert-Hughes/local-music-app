use crate::model::{Playlist, PlaylistArt, Track};
use icu_normalizer::DecomposingNormalizer;
use sha2::{Digest, Sha256};
use std::collections::{BTreeMap, HashMap, HashSet};
use unicode_general_category::{GeneralCategory, get_general_category};

const BUILT_INS: [&str; 3] = ["Main", "All", "Christmas"];
pub fn lower(s: &str) -> String {
    s.to_lowercase()
}
pub fn hash_id(s: &str) -> String {
    format!("{:x}", Sha256::digest(s.as_bytes()))
}

/// Normalize path separators and dot components without traversing above the root.
/// Distinct case-sensitive paths are retained; playlist matching explicitly folds case.
pub fn normalized(path: &str) -> Option<String> {
    let replaced = path.replace('\\', "/");
    let mut parts = Vec::new();
    for part in replaced.split('/') {
        match part {
            "" | "." => {}
            ".." => {
                parts.pop()?;
            }
            _ => parts.push(part),
        }
    }
    Some(parts.join("/"))
}
fn absolute(path: &str) -> bool {
    let p = path.replace('\\', "/");
    p.starts_with('/')
        || p.contains(":/")
        || p.as_bytes()
            .get(1)
            .is_some_and(|x| *x == b':' && p.as_bytes()[0].is_ascii_alphabetic())
}
pub fn stable_track_id(path: &str) -> Option<String> {
    if absolute(path) {
        return None;
    }
    let p = normalized(path)?;
    if p.is_empty() || p.contains('\0') {
        return None;
    }
    Some(hash_id(&format!("track:path:v1\0{p}")))
}
pub fn playlist(name: &str, location: &str, content: &str, tracks: &[Track]) -> Playlist {
    let mut index: HashMap<String, Vec<usize>> = HashMap::new();
    for (i, track) in tracks.iter().enumerate() {
        if let Some(path) = normalized(&track.path) {
            index.entry(lower(&path)).or_default().push(i);
        }
    }
    let location = location.replace('\\', "/");
    let parent = location
        .rsplit_once('/')
        .map(|(p, _)| p)
        .unwrap_or_default();
    let mut result = Playlist::new(name, vec![]);
    let content = content.strip_prefix('\u{feff}').unwrap_or(content);
    for raw in content
        .split(['\r', '\n'])
        .map(str::trim)
        .filter(|s| !s.is_empty() && !s.starts_with('#'))
    {
        let p = raw
            .strip_prefix('"')
            .and_then(|s| s.strip_suffix('"'))
            .unwrap_or(raw)
            .replace('\\', "/");
        let direct = if !absolute(&p) && !parent.is_empty() {
            normalized(&format!("{parent}/{p}"))
        } else {
            normalized(&p)
        };
        // A relative reference escaping the selected tree is never a suffix candidate.
        let Some(direct) = direct else {
            result.missing.push(raw.to_owned());
            continue;
        };
        let direct = lower(&direct);
        let full = normalized(&p).map(|p| lower(&p));
        let resolved = match index.get(&direct) {
            Some(entries) => (entries.len() == 1).then(|| entries[0]),
            None => full.as_ref().and_then(|full| match index.get(full) {
                Some(entries) => (entries.len() == 1).then(|| entries[0]),
                None => {
                    let mut matches = index
                        .iter()
                        .filter(|(key, _)| {
                            full.len() > key.len() && full.ends_with(&format!("/{key}"))
                        })
                        .flat_map(|(_, entries)| entries.iter().copied());
                    let first = matches.next()?;
                    matches.next().is_none().then_some(first)
                }
            }),
        };
        if let Some(i) = resolved {
            result.members.push(i);
        } else {
            result.missing.push(raw.to_owned());
        }
    }
    result
}
pub fn playlist_names(names: &[String]) -> Vec<String> {
    let mut result = BUILT_INS
        .iter()
        .map(|name| {
            names
                .iter()
                .find(|s| s.eq_ignore_ascii_case(name))
                .cloned()
                .unwrap_or_else(|| (*name).to_owned())
        })
        .collect::<Vec<_>>();
    let mut extra: BTreeMap<String, String> = BTreeMap::new();
    for name in names {
        if !BUILT_INS.iter().any(|b| name.eq_ignore_ascii_case(b)) {
            extra.entry(lower(name)).or_insert_with(|| name.clone());
        }
    }
    result.extend(extra.into_values());
    result
}
pub fn ordered_list_indices(names: &[String]) -> Vec<usize> {
    let mut entries = (0..names.len()).collect::<Vec<_>>();
    entries.sort_by_cached_key(|&i| {
        let low = lower(&names[i]);
        let rank = match low.as_str() {
            "main" => 0,
            "all" => 1,
            "christmas" => 2,
            _ => 3,
        };
        (rank, low)
    });
    entries
}
pub fn generated(tracks: &[Track]) -> Vec<Playlist> {
    let mut rated = tracks
        .iter()
        .enumerate()
        .filter(|(_, t)| t.rating().unwrap_or(-1) >= 3)
        .map(|(i, _)| i)
        .collect::<Vec<_>>();
    rated.sort_by(|&a, &b| {
        tracks[b]
            .added()
            .cmp(tracks[a].added())
            .then_with(|| lower(&tracks[a].path).cmp(&lower(&tracks[b].path)))
    });
    vec![
        Playlist::new(
            "Main",
            rated
                .iter()
                .copied()
                .filter(|&i| !tracks[i].seasonal_only())
                .collect(),
        ),
        Playlist::new(
            "Christmas",
            rated
                .iter()
                .copied()
                .filter(|&i| tracks[i].christmas())
                .collect(),
        ),
        Playlist::new("All", rated),
    ]
}
fn filename(path: &str) -> &str {
    path.rsplit('/').next().unwrap_or(path)
}
fn parent(path: &str) -> &str {
    path.rsplit_once('/').map(|(p, _)| p).unwrap_or_default()
}
fn ext(path: &str) -> String {
    path.rsplit_once('.')
        .map(|(_, ext)| lower(ext))
        .unwrap_or_default()
}
fn base(path: &str) -> &str {
    path.rsplit_once('.').map(|(base, _)| base).unwrap_or(path)
}
fn image_rank(path: &str) -> Option<usize> {
    ["png", "jpg", "jpeg"].iter().position(|x| *x == ext(path))
}
pub fn is_image(path: &str) -> bool {
    image_rank(path).is_some()
}
pub fn playlist_art(path: &str, candidates: &[PlaylistArt]) -> Option<usize> {
    if !matches!(ext(filename(path)).as_str(), "m3u" | "m3u8") {
        return None;
    }
    let stem = lower(base(filename(path)));
    candidates
        .iter()
        .enumerate()
        .filter(|(_, art)| {
            parent(&art.path) == parent(path)
                && image_rank(&art.path).is_some()
                && lower(base(filename(&art.path))) == stem
        })
        .min_by_key(|(_, art)| (image_rank(&art.path), &art.path, &art.uri))
        .map(|(i, _)| i)
}
/// A legacy tab icon is distinct from the full-colour playlist art.
pub fn playlist_mono_art(path: &str, candidates: &[PlaylistArt]) -> Option<usize> {
    if !matches!(ext(filename(path)).as_str(), "m3u" | "m3u8") {
        return None;
    }
    let stem = format!("{}.mono", lower(base(filename(path))));
    candidates
        .iter()
        .enumerate()
        .filter(|(_, art)| {
            parent(&art.path) == parent(path)
                && ext(&art.path) == "png"
                && lower(base(filename(&art.path))) == stem
        })
        .min_by_key(|(_, art)| (&art.path, &art.uri))
        .map(|(i, _)| i)
}
pub fn artwork_revision(art: &PlaylistArt) -> String {
    format!("{}|{}|{}", art.uri, art.modified, art.size)
}

#[derive(Clone)]
struct DocumentPath<'a> {
    volume: &'a str,
    segments: Vec<&'a str>,
}
impl<'a> DocumentPath<'a> {
    fn parse(id: &'a str) -> Option<Self> {
        let (volume, path) = id.split_once(':')?;
        if volume.is_empty() || volume.contains('/') {
            return None;
        }
        let segments = if path.is_empty() {
            vec![]
        } else {
            path.split('/').collect()
        };
        if segments.iter().any(|s| matches!(*s, "" | "." | "..")) {
            return None;
        }
        Some(Self { volume, segments })
    }
    fn within(&self, root: &Self) -> bool {
        self.volume == root.volume && self.segments.starts_with(&root.segments)
    }
    fn id(&self) -> String {
        format!("{}:{}", self.volume, self.segments.join("/"))
    }
}
fn disc_folder(name: &str) -> bool {
    let lower = lower(name);
    let digits = ["disc", "disk", "cd"]
        .iter()
        .find_map(|p| lower.strip_prefix(p))
        .map(|s| s.trim_start_matches([' ', '_', '-']))
        .unwrap_or(&lower);
    !digits.is_empty() && digits.bytes().all(|b| b.is_ascii_digit())
}
pub fn artwork_directories(root: &str, track: &str) -> Vec<String> {
    let (Some(root), Some(mut track)) = (DocumentPath::parse(root), DocumentPath::parse(track))
    else {
        return vec![];
    };
    if !track.within(&root) || track.segments.len() <= root.segments.len() {
        return vec![];
    }
    track.segments.pop();
    let mut result = vec![track.id()];
    if track.segments.last().is_some_and(|s| disc_folder(s)) {
        track.segments.pop();
        if track.within(&root) {
            result.push(track.id());
        }
    }
    result
}
pub fn direct_child(directory: &str, child: &str) -> bool {
    match (DocumentPath::parse(directory), DocumentPath::parse(child)) {
        (Some(d), Some(c)) => c.within(&d) && c.segments.len() == d.segments.len() + 1,
        _ => false,
    }
}
pub fn artwork_rank(name: &str) -> Option<usize> {
    let lower = lower(name);
    [
        "cover.jpg",
        "cover.png",
        "cover.jpeg",
        "folder.jpg",
        "folder.png",
        "folder.jpeg",
    ]
    .iter()
    .position(|n| *n == lower)
}

/// Platform-neutral version for a Windows or SAF path adapter. Never accesses the filesystem.
pub fn relative_artwork_directories(track: &str) -> Vec<String> {
    let Some(path) = normalized(track) else {
        return vec![];
    };
    if absolute(track) || path.is_empty() {
        return vec![];
    }
    let folder = parent(&path);
    let mut result = vec![folder.to_owned()];
    if !folder.is_empty() && disc_folder(filename(folder)) {
        result.push(parent(folder).to_owned());
    }
    result
}

pub fn search_fold(text: &str) -> String {
    DecomposingNormalizer::new_nfd()
        .normalize(text)
        .chars()
        .filter(|&ch| {
            !matches!(
                get_general_category(ch),
                GeneralCategory::NonspacingMark
                    | GeneralCategory::SpacingMark
                    | GeneralCategory::EnclosingMark
            )
        })
        .flat_map(char::to_lowercase)
        .collect()
}
pub(crate) fn car_haystack(track: &Track) -> String {
    search_fold(
        &[
            track.title(),
            track.artist(),
            track.album(),
            track.tag("GENRE"),
        ]
        .join(" "),
    )
}
pub fn car_matches(track: &Track, query: &str) -> bool {
    let query = search_fold(query);
    let haystack = car_haystack(track);
    query.split_whitespace().all(|word| haystack.contains(word))
}
pub fn car_search(tracks: &[Track], query: &str) -> Vec<usize> {
    crate::search_index::SearchIndex::new(tracks).car(query)
}
pub fn matching_lists(names: &[String], query: &str) -> Vec<usize> {
    if query.trim().is_empty() {
        return vec![];
    }
    let query = search_fold(query.trim());
    names
        .iter()
        .enumerate()
        .filter(|(_, s)| search_fold(s).contains(&query))
        .map(|(i, _)| i)
        .collect()
}
pub fn phone_filter(tracks: &[Track], query: &str, rating: bool, christmas: bool) -> Vec<usize> {
    crate::search_index::SearchIndex::new(tracks).phone(query, rating, christmas)
}
pub fn order_tracks(tracks: &[Track]) -> Vec<usize> {
    let mut order = (0..tracks.len()).collect::<Vec<_>>();
    order.sort_by_cached_key(|&i| lower(tracks[i].title()));
    order
}
pub fn voice_select(tracks: &[Track], lists: &[Playlist], query: &str) -> Playlist {
    if query.trim().is_empty() {
        return lists
            .iter()
            .find(|l| l.name.eq_ignore_ascii_case("Main"))
            .cloned()
            .unwrap_or_else(|| Playlist::new("Library", (0..tracks.len()).collect()));
    }
    let names = lists.iter().map(|l| l.name.clone()).collect::<Vec<_>>();
    let matches = matching_lists(&names, query);
    if let Some(i) = matches
        .iter()
        .copied()
        .find(|&i| lower(&lists[i].name) == lower(query.trim()))
    {
        return lists[i].clone();
    }
    let songs = car_search(tracks, query);
    if !songs.is_empty() {
        return Playlist::new("Search results", songs);
    }
    matches
        .first()
        .map(|&i| lists[i].clone())
        .unwrap_or_else(|| Playlist::new("Search results", vec![]))
}
pub fn unique_stable_ids(tracks: &[Track]) -> HashMap<String, usize> {
    let mut found = HashMap::new();
    let mut duplicates = HashSet::new();
    for (i, t) in tracks.iter().enumerate() {
        if let Some(id) = stable_track_id(&t.path) {
            if found.insert(id.clone(), i).is_some() {
                duplicates.insert(id);
            }
        }
    }
    found.retain(|id, _| !duplicates.contains(id));
    found
}
pub fn fast_scroll_index(size: i32, fraction: f32) -> i32 {
    if size <= 0 {
        -1
    } else {
        (fraction.clamp(0.0, 1.0) * (size - 1) as f32).round_ties_even() as i32
    }
}
pub fn scroll_position(index: i32, size: i32) -> String {
    if index >= 0 && index < size {
        format!("{}/{size}", index + 1)
    } else {
        String::new()
    }
}
