use crate::{library, model::Track};
use serde::{Deserialize, Serialize};
use std::collections::{HashMap, HashSet};

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Checkpoint {
    pub queue: Vec<String>,
    pub index: i32,
    pub position_ms: i64,
    #[serde(default)]
    pub title: Option<String>,
    #[serde(default)]
    pub shuffled: bool,
    #[serde(default)]
    pub repeat_mode: i32,
    #[serde(default)]
    pub shuffle_order: Option<Vec<i32>>,
    /// Optional portable path IDs, separate from existing Android SAF locators.
    #[serde(default)]
    pub stable_queue: Option<Vec<String>>,
    /// Adapter-specific root identity. Stable relocation is only allowed for that root.
    #[serde(default)]
    pub library_root: Option<String>,
}
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct RestorePlan {
    /// Indices of library tracks in the reconstructed queue, including duplicates.
    pub members: Vec<usize>,
    pub index: usize,
    pub position_ms: i64,
    pub shuffle_order: Option<Vec<i32>>,
}
pub fn valid_order(order: Option<&[i32]>, count: usize) -> Option<Vec<i32>> {
    order
        .filter(|o| {
            o.len() == count
                && o.iter().all(|&i| i >= 0 && (i as usize) < count)
                && o.iter().copied().collect::<HashSet<_>>().len() == count
        })
        .map(<[i32]>::to_vec)
}
pub fn normalize_checkpoint(mut saved: Checkpoint) -> Option<Checkpoint> {
    if saved.queue.is_empty() || saved.queue.iter().any(|s| s.trim().is_empty()) {
        return None;
    }
    saved.position_ms = saved.position_ms.max(0);
    saved.repeat_mode = saved.repeat_mode.clamp(0, 2);
    saved.shuffle_order = valid_order(saved.shuffle_order.as_deref(), saved.queue.len());
    saved.stable_queue = saved.stable_queue.filter(|v| {
        v.len() == saved.queue.len()
            && v.iter()
                .all(|id| id.len() == 64 && id.bytes().all(|x| x.is_ascii_hexdigit()))
    });
    Some(saved)
}
pub fn portable_queue(ids: &[String], library: &[Track]) -> Option<Vec<String>> {
    let by_uri = library
        .iter()
        .map(|t| (&t.uri, t))
        .collect::<HashMap<_, _>>();
    let unique = library::unique_stable_ids(library);
    ids.iter()
        .map(|id| {
            let track = by_uri.get(id)?;
            let stable = library::stable_track_id(&track.path)?;
            unique.contains_key(&stable).then_some(stable)
        })
        .collect()
}
pub fn resolve(saved: &Checkpoint, library: &[Track], root: Option<&str>) -> Option<RestorePlan> {
    if saved.queue.is_empty() {
        return None;
    }
    let by_uri = library
        .iter()
        .enumerate()
        .map(|(i, t)| (&t.uri, i))
        .collect::<HashMap<_, _>>();
    let stable = if root.is_some()
        && saved.library_root.as_deref() == root
        && saved
            .stable_queue
            .as_ref()
            .is_some_and(|v| v.len() == saved.queue.len())
    {
        Some(library::unique_stable_ids(library))
    } else {
        None
    };
    let available = saved
        .queue
        .iter()
        .enumerate()
        .filter_map(|(i, id)| {
            by_uri
                .get(id)
                .copied()
                .or_else(|| {
                    stable
                        .as_ref()?
                        .get(saved.stable_queue.as_ref()?.get(i)?)
                        .copied()
                })
                .map(|idx| (i, idx))
        })
        .collect::<Vec<_>>();
    if available.is_empty() {
        return None;
    }
    let mapping = available
        .iter()
        .enumerate()
        .map(|(i, (original, _))| (*original, i))
        .collect::<HashMap<_, _>>();
    let saved_index = saved.index.clamp(0, (saved.queue.len() - 1) as i32) as usize;
    let order = valid_order(saved.shuffle_order.as_deref(), saved.queue.len());
    let traversal = if saved.shuffled {
        order
            .clone()
            .unwrap_or_else(|| (0..saved.queue.len() as i32).collect())
    } else {
        (0..saved.queue.len() as i32).collect()
    };
    let cursor = traversal
        .iter()
        .position(|&i| i as usize == saved_index)
        .unwrap_or(0);
    let index = mapping
        .get(&saved_index)
        .copied()
        .or_else(|| {
            traversal[cursor + 1..]
                .iter()
                .find_map(|&i| mapping.get(&(i as usize)).copied())
        })
        .or_else(|| {
            traversal[..cursor]
                .iter()
                .rev()
                .find_map(|&i| mapping.get(&(i as usize)).copied())
        })
        .unwrap_or(0);
    let (original, track) = available[index];
    let position_ms = if original != saved_index || saved.index != saved_index as i32 {
        0
    } else {
        let duration = library[track].duration_ms;
        let pos = saved.position_ms.max(0);
        if duration > 0 {
            pos.min(duration - 1)
        } else {
            pos
        }
    };
    Some(RestorePlan {
        members: available.into_iter().map(|(_, idx)| idx).collect(),
        index,
        position_ms,
        shuffle_order: order.map(|o| {
            o.into_iter()
                .filter_map(|i| mapping.get(&(i as usize)).map(|&i| i as i32))
                .collect()
        }),
    })
}

pub fn queue_initial(order: &[i32], current: i32, size: i32) -> usize {
    let pos = order.iter().position(|&i| i == current).unwrap_or(0) as i32;
    (pos - 1.min(size / 4)).clamp(0, order.len().saturating_sub(1) as i32) as usize
}
pub fn queue_page(order: &[i32], start: i32, size: i32) -> Vec<i32> {
    order
        .iter()
        .skip(start.clamp(0, order.len() as i32) as usize)
        .take(size.max(1) as usize)
        .copied()
        .collect()
}
pub fn direct_count(size: i32) -> i32 {
    if size <= 100 { size.max(0) } else { 20 }
}
/// Ranges are inclusive first/last positions in original order.
pub fn sections(size: i32) -> Vec<[i32; 2]> {
    if size <= 100 {
        return vec![];
    }
    let mut ranges = vec![[20, 99]];
    ranges.extend(
        (100..size)
            .step_by(100)
            .map(|i| [i, i.saturating_add(100).min(size) - 1]),
    );
    ranges
}
#[derive(Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct CalBrowsePlan {
    pub direct: i32,
    pub groups: Vec<[i32; 2]>,
}
pub fn cal_browse(size: i32, limit: i32, page_size: i32) -> CalBrowsePlan {
    let size = size.max(0);
    let direct = if size <= 100 && size.saturating_add(2) <= limit {
        size
    } else {
        20.min((limit - 5).max(0)).min(size)
    };
    let page = page_size.max(1);
    let groups = (direct..size)
        .step_by(page as usize)
        .map(|i| [i, i.saturating_add(page).min(size) - 1])
        .collect();
    CalBrowsePlan { direct, groups }
}
#[derive(Debug, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct NamedQueue {
    pub name: String,
    pub ids: Vec<String>,
}
pub fn infer_title(library: &[String], lists: &[NamedQueue], ids: &[String]) -> Option<String> {
    if ids.is_empty() {
        return None;
    }
    let mut names = lists
        .iter()
        .filter(|l| l.ids == ids)
        .map(|l| l.name.clone())
        .collect::<Vec<_>>();
    if library == ids {
        names.push("Library".to_owned());
    }
    (names.len() == 1).then(|| names.remove(0))
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize, Default)]
#[serde(rename_all = "camelCase")]
enum Phase {
    #[default]
    Startup,
    Explicit,
    Selection,
    Ready,
    Closed,
}
#[derive(Debug, Clone, Serialize, Deserialize, Default)]
#[serde(rename_all = "camelCase")]
pub struct RestoreGate {
    #[serde(default)]
    phase: Phase,
    #[serde(default)]
    generation: i64,
    #[serde(default)]
    writable: bool,
    #[serde(default)]
    writable_before_selection: bool,
}
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(tag = "action", rename_all = "camelCase")]
pub enum GateAction {
    BeginExplicitResume,
    CanRestore {
        token: i64,
        #[serde(rename = "playerEmpty")]
        player_empty: bool,
    },
    FinishRestore {
        token: i64,
        explicit: bool,
    },
    BeginSelection,
    IsSelection {
        token: i64,
    },
    FinishSelection {
        token: i64,
        applied: bool,
    },
    TransportChanged,
    Close,
    Status,
}
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct GateResult {
    pub state: RestoreGate,
    pub token: i64,
    pub result: Option<bool>,
    pub issued_token: Option<i64>,
    pub can_checkpoint: bool,
    pub selection_pending: bool,
    pub explicit_pending: bool,
}
impl RestoreGate {
    pub fn apply(mut self, action: GateAction) -> GateResult {
        let mut result = None;
        let mut issued_token = None;
        match action {
            GateAction::BeginExplicitResume => {
                if !matches!(self.phase, Phase::Selection | Phase::Closed) {
                    self.phase = Phase::Explicit;
                    self.writable = false;
                    self.generation = self.generation.saturating_add(1);
                    issued_token = Some(self.generation);
                }
            }
            GateAction::CanRestore {
                token,
                player_empty,
            } => {
                result = Some(
                    player_empty
                        && token == self.generation
                        && matches!(self.phase, Phase::Startup | Phase::Explicit),
                )
            }
            GateAction::FinishRestore { token, explicit } => {
                let matches = token == self.generation
                    && self.phase
                        == if explicit {
                            Phase::Explicit
                        } else {
                            Phase::Startup
                        };
                if matches {
                    self.phase = Phase::Ready;
                    self.writable = explicit;
                }
                result = Some(matches);
            }
            GateAction::BeginSelection => {
                if self.phase != Phase::Closed {
                    if self.phase != Phase::Selection {
                        self.writable_before_selection = self.writable;
                    }
                    self.phase = Phase::Selection;
                    self.writable = false;
                    self.generation = self.generation.saturating_add(1);
                    issued_token = Some(self.generation);
                }
            }
            GateAction::IsSelection { token } => {
                result = Some(self.phase == Phase::Selection && token == self.generation)
            }
            GateAction::FinishSelection { token, applied } => {
                let matches = self.phase == Phase::Selection && token == self.generation;
                if matches {
                    self.phase = Phase::Ready;
                    self.writable = applied || self.writable_before_selection;
                }
                result = Some(matches);
            }
            GateAction::TransportChanged => {
                if self.phase == Phase::Ready {
                    self.writable = true;
                }
            }
            GateAction::Close => {
                self.phase = Phase::Closed;
                self.generation = self.generation.saturating_add(1);
                self.writable = false;
            }
            GateAction::Status => {}
        }
        GateResult {
            can_checkpoint: self.phase == Phase::Ready && self.writable,
            selection_pending: self.phase == Phase::Selection,
            explicit_pending: self.phase == Phase::Explicit,
            token: self.generation,
            state: self,
            result,
            issued_token,
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct SkipState {
    pub from: i32,
    pub to: i32,
    pub position_ms: i64,
}
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(tag = "action", rename_all = "camelCase")]
pub enum SkipAction {
    Next {
        from: i32,
        to: i32,
        #[serde(rename = "positionMs")]
        position_ms: i64,
    },
    Previous {
        current: i32,
        previous: i32,
        navigates: bool,
    },
    Invalidate,
}
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SkipResult {
    pub state: Option<SkipState>,
    pub position_ms: Option<i64>,
}
pub fn skip_apply(mut state: Option<SkipState>, action: SkipAction) -> SkipResult {
    let mut position_ms = None;
    match action {
        SkipAction::Next {
            from,
            to,
            position_ms,
        } => {
            if from >= 0 && to >= 0 && from != to {
                state = Some(SkipState {
                    from,
                    to,
                    position_ms: position_ms.max(0),
                });
            }
        }
        SkipAction::Previous {
            current,
            previous,
            navigates,
        } => {
            if navigates && current != previous {
                position_ms = state
                    .take()
                    .filter(|s| s.from == previous && s.to == current)
                    .map(|s| s.position_ms);
            }
        }
        SkipAction::Invalidate => {
            state = None;
        }
    }
    SkipResult { state, position_ms }
}

// SplitMix64 is a small deterministic seeded generator. No global RNG state or
// platform-specific shuffle algorithm is needed. Rejection sampling avoids modulo bias.
fn next_random(seed: &mut u64) -> u64 {
    *seed = seed.wrapping_add(0x9e3779b97f4a7c15);
    let mut z = *seed;
    z = (z ^ (z >> 30)).wrapping_mul(0xbf58476d1ce4e5b9);
    z = (z ^ (z >> 27)).wrapping_mul(0x94d049bb133111eb);
    z ^ (z >> 31)
}
fn random_below(seed: &mut u64, bound: u64) -> usize {
    let threshold = bound.wrapping_neg() % bound;
    loop {
        let n = next_random(seed);
        if n >= threshold {
            return (n % bound) as usize;
        }
    }
}
pub fn shuffle_order(count: i32, seed: i64, start: Option<i32>) -> Vec<i32> {
    if count <= 0 || count > 1_000_000 {
        return vec![];
    }
    let mut order = (0..count).collect::<Vec<_>>();
    let mut state = seed as u64;
    for i in (1..order.len()).rev() {
        let j = random_below(&mut state, (i + 1) as u64);
        order.swap(i, j);
    }
    if let Some(start) = start.filter(|&i| i >= 0 && i < count) {
        // Removing then inserting, rather than swapping the first entry,
        // retains a uniform random order conditional on the pinned first item.
        if let Some(i) = order.iter().position(|&x| x == start) {
            order.remove(i);
            order.insert(0, start);
        }
    }
    order
}
/// Navigation follows the actual permutation, not the underlying playlist index.
/// Repeat-one holds on natural completion but manual Next/Previous treats it as off.
pub fn traverse(
    order: &[i32],
    current: i32,
    direction: i32,
    repeat_mode: i32,
    manual: bool,
) -> Option<i32> {
    if !matches!(direction, -1 | 1) || valid_order(Some(order), order.len()).is_none() {
        return None;
    }
    let position = order.iter().position(|&i| i == current)?;
    if repeat_mode == 1 && !manual {
        return Some(current);
    }
    let target = position as i64 + direction as i64;
    if target >= 0 && (target as usize) < order.len() {
        Some(order[target as usize])
    } else if repeat_mode == 2 {
        if direction > 0 {
            order.first().copied()
        } else {
            order.last().copied()
        }
    } else {
        None
    }
}
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PreviousAction {
    pub index: i32,
    pub position_ms: i64,
    pub navigates: bool,
}
/// Given a platform engine's actual preceding item, decide rewind vs navigation
/// without reproducing the threshold logic independently in each frontend.
pub fn previous_action(
    current: i32,
    previous: Option<i32>,
    position_ms: i64,
    max_rewind_ms: i64,
    force_previous: bool,
) -> PreviousAction {
    if let Some(index) = previous.filter(|&i| i >= 0 && i != current) {
        if force_previous || position_ms <= max_rewind_ms {
            return PreviousAction {
                index,
                position_ms: 0,
                navigates: true,
            };
        }
    }
    PreviousAction {
        index: current,
        position_ms: if force_previous {
            position_ms.max(0)
        } else {
            0
        },
        navigates: false,
    }
}
pub fn previous_navigation(
    order: &[i32],
    current: i32,
    repeat_mode: i32,
    position_ms: i64,
    max_rewind_ms: i64,
    force_previous: bool,
) -> PreviousAction {
    previous_action(
        current,
        traverse(order, current, -1, repeat_mode, true),
        position_ms,
        max_rewind_ms,
        force_previous,
    )
}
