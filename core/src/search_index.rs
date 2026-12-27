use crate::{library, model::Track};
use std::{
    collections::HashMap,
    sync::{
        Arc, Mutex, OnceLock,
        atomic::{AtomicU64, Ordering},
    },
};

#[derive(Debug)]
struct Entry {
    phone_fields: Vec<String>,
    car_text: String,
    rated: bool,
    christmas: bool,
}
#[derive(Debug)]
pub struct SearchIndex {
    entries: Vec<Entry>,
}
impl SearchIndex {
    pub fn new(tracks: &[Track]) -> Self {
        Self {
            entries: tracks
                .iter()
                .map(|t| Entry {
                    phone_fields: [t.title(), t.artist(), t.album(), &t.path]
                        .into_iter()
                        .chain(t.tags.values().flatten().map(String::as_str))
                        .map(library::lower)
                        .collect(),
                    car_text: library::car_haystack(t),
                    rated: t.rating().unwrap_or(0) >= 3,
                    christmas: t.christmas(),
                })
                .collect(),
        }
    }
    pub fn phone(&self, query: &str, rating: bool, christmas: bool) -> Vec<usize> {
        let blank = query.trim().is_empty();
        let query = library::lower(query);
        self.entries
            .iter()
            .enumerate()
            .filter(|(_, t)| {
                (!rating || t.rated)
                    && (!christmas || t.christmas)
                    && (blank || t.phone_fields.iter().any(|s| s.contains(&query)))
            })
            .map(|(i, _)| i)
            .collect()
    }
    pub fn car(&self, query: &str) -> Vec<usize> {
        if query.trim().is_empty() {
            return vec![];
        }
        let words = library::search_fold(query);
        let words = words.split_whitespace().collect::<Vec<_>>();
        self.entries
            .iter()
            .enumerate()
            .filter(|(_, t)| words.iter().all(|w| t.car_text.contains(w)))
            .map(|(i, _)| i)
            .collect()
    }
}

// In-process handles only. Do not retain adapter paths or raw Tag maps or open any files.
// The registry is bounded and a cloned Arc lets concurrent queries finish safely after release.
static REGISTRY: OnceLock<Mutex<HashMap<u64, Arc<SearchIndex>>>> = OnceLock::new();
static NEXT: AtomicU64 = AtomicU64::new(1);
fn registry() -> &'static Mutex<HashMap<u64, Arc<SearchIndex>>> {
    REGISTRY.get_or_init(|| Mutex::new(HashMap::new()))
}
pub fn create(tracks: &[Track]) -> Result<u64, String> {
    if tracks.len() > 1_000_000 {
        return Err("Too many tracks for search index".into());
    }
    let index = Arc::new(SearchIndex::new(tracks));
    let mut entries = registry()
        .lock()
        .map_err(|_| "Search index unavailable".to_owned())?;
    if entries.len() >= 16 {
        return Err("Too many open search indexes".into());
    }
    let id = NEXT.fetch_add(1, Ordering::Relaxed);
    if id == 0 || entries.contains_key(&id) {
        return Err("Search index ID exhausted".into());
    }
    entries.insert(id, index);
    Ok(id)
}
pub fn search(
    id: u64,
    mode: &str,
    query: &str,
    rating: bool,
    christmas: bool,
) -> Result<Vec<usize>, String> {
    let index = registry()
        .lock()
        .map_err(|_| "Search index unavailable".to_owned())?
        .get(&id)
        .cloned()
        .ok_or_else(|| "Unknown or released search index".to_owned())?;
    match mode {
        "car" => Ok(index.car(query)),
        "phone" => Ok(index.phone(query, rating, christmas)),
        _ => Err("Invalid search mode".into()),
    }
}
pub fn release(id: u64) -> Result<bool, String> {
    Ok(registry()
        .lock()
        .map_err(|_| "Search index unavailable".to_owned())?
        .remove(&id)
        .is_some())
}
