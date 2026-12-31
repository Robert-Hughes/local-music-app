use local_music_core::opus;
use local_music_core::{
    call, dispatch,
    flac::{self, Reader},
    library as lib,
    model::{Playlist, PlaylistArt, Snapshot, Track},
    playback as p, snapshot,
};
use serde_json::json;
use std::io::Cursor;

fn track(path: &str, uri: &str, tags: &[(&str, &[&str])]) -> Track {
    Track {
        path: path.into(),
        uri: uri.into(),
        duration_ms: 120_000,
        tags: tags
            .iter()
            .map(|(k, v)| (k.to_string(), v.iter().map(|s| s.to_string()).collect()))
            .collect(),
    }
}
fn checkpoint(queue: &[&str], index: i32) -> p::Checkpoint {
    p::Checkpoint {
        queue: queue.iter().map(|s| s.to_string()).collect(),
        index,
        position_ms: 54_321,
        title: Some("Example".into()),
        shuffled: false,
        repeat_mode: 2,
        shuffle_order: None,
        stable_queue: None,
        library_root: None,
    }
}
fn art(path: &str) -> PlaylistArt {
    PlaylistArt {
        path: path.into(),
        uri: format!("mock:{path}"),
        modified: 12,
        size: 34,
    }
}
#[test]
fn windows_paths_bom_comments_order_and_duplicate_occurrences() {
    let tracks = vec![
        track("Artist/Alpha.flac", "a", &[]),
        track("Artist/Beta.flac", "b", &[]),
        track("Other/Beta.flac", "c", &[]),
    ];
    let m = lib::playlist(
        "Mix",
        "lists/Mix.m3u8",
        "\u{feff}#EXTM3U\r\n../Artist\\Beta.flac\r\nD:\\Fake\\Music\\Artist\\Alpha.flac\n\"../Other/Beta.flac\"\n../Artist/Beta.flac\nBeta.flac\n../../Artist/Alpha.flac",
        &tracks,
    );
    assert_eq!(m.members, vec![1, 0, 2, 1]);
    assert_eq!(m.missing, vec!["Beta.flac", "../../Artist/Alpha.flac"]);
}
#[test]
fn duplicate_paths_case_fold_is_ambiguous_but_stable_ids_are_distinct() {
    let tracks = vec![
        track("Dir/Track.flac", "a", &[]),
        track("dir/track.flac", "b", &[]),
    ];
    let m = lib::playlist("Mix", "Mix.m3u", "Dir/Track.flac", &tracks);
    assert!(m.members.is_empty());
    assert_eq!(m.missing, vec!["Dir/Track.flac"]);
    assert_ne!(
        lib::stable_track_id(&tracks[0].path),
        lib::stable_track_id(&tracks[1].path)
    );
    assert_eq!(
        lib::stable_track_id("Dir\\Track.flac"),
        lib::stable_track_id("Dir/Track.flac")
    );
    assert!(lib::stable_track_id("../outside.flac").is_none());
    assert!(lib::stable_track_id("C:\\outside.flac").is_none());
}
#[test]
fn generated_ratings_seasons_and_added_order() {
    let tracks = vec![
        track(
            "a.flac",
            "a",
            &[
                ("RATING", &["3"]),
                ("SEASON", &["Christmas"]),
                ("ADDED", &["2020"]),
            ],
        ),
        track(
            "b.flac",
            "b",
            &[
                ("RATING", &["5"]),
                ("SEASON", &["Christmas", "Winter"]),
                ("SEASONAL_ONLY", &["1"]),
                ("ADDED", &["2021"]),
            ],
        ),
        track("c.flac", "c", &[("RATING", &["0"])]),
        track("d.flac", "d", &[]),
    ];
    let lists = lib::generated(&tracks);
    assert_eq!(lists[0].members, vec![0]);
    assert_eq!(lists[1].members, vec![1, 0]);
    assert_eq!(lists[2].members, vec![1, 0]);
    assert_eq!(
        lib::playlist_names(&["Workout".into(), "main".into(), "Driving".into()]),
        vec!["main", "All", "Christmas", "Driving", "Workout"]
    );
}
#[test]
fn sidecar_case_directory_extension_and_order() {
    let candidates = vec![
        art("lists/Main.jpeg"),
        art("Main.png"),
        art("lists/MAIN.PNG"),
        art("lists/Main.jpg"),
        art("lists/main.png"),
    ];
    assert_eq!(lib::playlist_art("lists/main.m3u8", &candidates), Some(2));
    assert_eq!(lib::playlist_art("Lists/main.m3u8", &candidates), None);
    assert_eq!(lib::playlist_art("lists/main.flac", &candidates), None);
    assert_ne!(
        lib::artwork_revision(&candidates[0]),
        lib::artwork_revision(&PlaylistArt {
            modified: 100,
            ..candidates[0].clone()
        })
    );
}
#[test]
fn artwork_nearest_parent_root_guard() {
    assert_eq!(
        lib::artwork_directories("primary:Music", "primary:Music/Artist/Album/CD 2/Song.flac"),
        vec![
            "primary:Music/Artist/Album/CD 2",
            "primary:Music/Artist/Album"
        ]
    );
    assert!(lib::artwork_directories("primary:Music", "primary:MusicExtra/a.flac").is_empty());
    assert!(lib::artwork_directories("primary:Music", "primary:Music/../secret.flac").is_empty());
    assert!(!lib::direct_child(
        "primary:Music",
        "primary:Music/Album/cover.png"
    ));
    assert!(lib::direct_child(
        "primary:Music",
        "primary:Music/COVER.JPG"
    ));
    assert_eq!(lib::artwork_rank("COVER.JPG"), Some(0));
    assert_eq!(
        lib::relative_artwork_directories("Artist/Album/disc_1/song.flac"),
        vec!["Artist/Album/disc_1", "Artist/Album"]
    );
}
#[test]
fn search_unicode_word_order_duplicates_and_phone_filter() {
    let a = track(
        "a.flac",
        "a",
        &[
            ("TITLE", &["Étoile"]),
            ("ALBUM", &["Night Sky"]),
            ("ARTIST", &["Example Artist"]),
            ("GENRE", &["Classical"]),
            ("RATING", &["3"]),
            ("CUSTOM", &["specialTag"]),
        ],
    );
    let b = track(
        "b.flac",
        "b",
        &[("TITLE", &["Elsewhere"]), ("RATING", &["4"])],
    );
    let tracks = vec![a.clone(), b, a];
    assert_eq!(lib::car_search(&tracks, "etoile ARTIST"), vec![0, 2]);
    assert_eq!(lib::car_search(&tracks, "night classical"), vec![0, 2]);
    assert_eq!(
        lib::phone_filter(&tracks, "specialTAG", true, false),
        vec![0, 2]
    );
    assert!(lib::phone_filter(&tracks, "specialTAG", true, true).is_empty());
    assert!(lib::car_search(&tracks, " ").is_empty());
}
fn comments(values: &[&str]) -> Vec<u8> {
    let mut body = vec![];
    fn text(body: &mut Vec<u8>, v: &str) {
        body.extend_from_slice(&(v.len() as u32).to_le_bytes());
        body.extend_from_slice(v.as_bytes());
    }
    text(&mut body, "synthetic");
    body.extend_from_slice(&(values.len() as u32).to_le_bytes());
    for s in values {
        text(&mut body, s);
    }
    body
}
fn block(out: &mut Vec<u8>, header: u8, body: &[u8]) {
    out.push(header);
    let n = body.len();
    out.extend_from_slice(&[(n >> 16) as u8, (n >> 8) as u8, n as u8]);
    out.extend_from_slice(body);
}
#[test]
fn flac_streaminfo_duration_and_repeated_tags_no_audio_needed() {
    let mut bytes = b"fLaC".to_vec();
    let mut info = [0; 34];
    let bits = (48_000u64 << 44) | 96_000;
    info[10..18].copy_from_slice(&bits.to_be_bytes());
    block(&mut bytes, 0, &info);
    block(&mut bytes, 6, &[1, 2, 3, 4]);
    block(
        &mut bytes,
        132,
        &comments(&[
            "TITLE=Test",
            "season=Christmas",
            "SEASON=Winter",
            "RATING=3",
            "CUSTOM=x=y",
        ]),
    );
    let (tags, duration) = flac::read_flac(&mut Reader(Cursor::new(bytes))).unwrap();
    assert_eq!(duration, 2000);
    assert_eq!(tags["SEASON"], vec!["Christmas", "Winter"]);
    assert_eq!(tags["CUSTOM"], vec!["x=y"]);
}
#[test]
fn flac_rejects_malformed_input_and_truncated_skip() {
    assert!(flac::read_flac(&mut Reader(&b"bad!"[..])).is_err());
    let mut bytes = b"fLaC".to_vec();
    bytes.extend_from_slice(&[134, 0, 0, 10, 1, 2]);
    assert!(flac::read_flac(&mut Reader(bytes.as_slice())).is_err());
    let mut bytes = b"fLaC".to_vec();
    block(&mut bytes, 132, &[0xff, 0xff, 0xff, 0x7f]);
    assert!(flac::read_flac(&mut Reader(bytes.as_slice())).is_err());
    let mut bytes = b"fLaC".to_vec();
    bytes.extend_from_slice(&[132, 0x90, 0, 0]);
    assert!(flac::read_flac(&mut Reader(bytes.as_slice())).is_err());
}
#[test]
fn snapshot_v2_roundtrip_root_scope_duplicate_references_and_reject_truncation() {
    let snap = Snapshot {
        tracks: vec![track("a.flac", "a", &[("GENRE", &["Rock", "Pop"])])],
        lists: vec![Playlist {
            name: "Main".into(),
            members: vec![0, 0],
            missing: vec!["missing.flac".into()],
            artwork: Some(art("Main.png")),
            mono_artwork: None,
        }],
        errors: vec!["test".into()],
    };
    let bytes = snapshot::encode("root", &snap).unwrap();
    assert_eq!(snapshot::decode(&bytes, "root").unwrap(), snap);
    assert!(snapshot::decode(&bytes, "other").is_err());
    assert!(snapshot::decode(&bytes[..bytes.len() - 1], "root").is_err());
    assert!(snapshot::decode(&[bytes.clone(), vec![1]].concat(), "root").is_err());
}
#[test]
fn snapshot_reads_legacy_v1_and_rejects_corrupt_counts() {
    fn text(b: &mut Vec<u8>, s: &str) {
        b.extend_from_slice(&(s.len() as i32).to_be_bytes());
        b.extend_from_slice(s.as_bytes());
    }
    let mut old = vec![];
    old.extend_from_slice(&1i32.to_be_bytes());
    text(&mut old, "root");
    old.extend_from_slice(&0i32.to_be_bytes());
    old.extend_from_slice(&1i32.to_be_bytes());
    text(&mut old, "Main");
    for _ in 0..3 {
        old.extend_from_slice(&0i32.to_be_bytes());
    }
    let restored = snapshot::decode(&old, "root").unwrap();
    assert_eq!(restored.lists, vec![Playlist::new("Main", vec![])]);
    let mut corrupt = old.clone();
    corrupt[12..16].copy_from_slice(&i32::MAX.to_be_bytes());
    assert!(snapshot::decode(&corrupt, "root").is_err());
}
#[test]
fn portable_queue_relocates_only_matching_root_and_unique_ids() {
    let a = track("A/song.flac", "old-a", &[]);
    let b = track("B/song.flac", "old-b", &[]);
    let mut saved = checkpoint(&["old-b", "old-a", "old-b"], 2);
    saved.stable_queue = p::portable_queue(&saved.queue, &[a.clone(), b.clone()]);
    saved.library_root = Some("root".into());
    let new = vec![
        Track {
            uri: "new-a".into(),
            ..a.clone()
        },
        Track {
            uri: "new-b".into(),
            ..b.clone()
        },
    ];
    let plan = p::resolve(&saved, &new, Some("root")).unwrap();
    assert_eq!(plan.members, vec![1, 0, 1]);
    assert_eq!(plan.index, 2);
    assert_eq!(plan.position_ms, 54_321);
    assert!(p::resolve(&saved, &new, Some("elsewhere")).is_none());
    let duplicate = vec![
        a.clone(),
        Track {
            uri: "other".into(),
            ..a
        },
    ];
    assert!(p::portable_queue(&["old-a".into()], &duplicate).is_none());
}
#[test]
fn restore_partial_shuffle_and_wrong_position() {
    let mut saved = checkpoint(&["a", "missing", "b", "c"], 1);
    saved.shuffled = true;
    saved.shuffle_order = Some(vec![0, 1, 3, 2]);
    let tracks = vec![
        track("a.flac", "a", &[]),
        track("b.flac", "b", &[]),
        track("c.flac", "c", &[]),
    ];
    let plan = p::resolve(&saved, &tracks, None).unwrap();
    assert_eq!(plan.members, vec![0, 1, 2]);
    assert_eq!(plan.index, 2);
    assert_eq!(plan.position_ms, 0);
    assert_eq!(plan.shuffle_order, Some(vec![0, 2, 1]));
    saved.shuffle_order = Some(vec![0, 0, 1, 2]);
    assert!(
        p::normalize_checkpoint(saved)
            .unwrap()
            .shuffle_order
            .is_none()
    );
}
#[test]
fn gate_rejects_stale_startup_and_superseded_explicit_resumption() {
    use p::GateAction::*;
    let s = p::RestoreGate::default().apply(BeginExplicitResume);
    let explicit = s.issued_token.unwrap();
    let s = s.state.apply(BeginSelection);
    let selection = s.issued_token.unwrap();
    assert!(!s.can_checkpoint);
    let s = s.state.apply(CanRestore {
        token: 0,
        player_empty: true,
    });
    assert_eq!(s.result, Some(false));
    let s = s.state.apply(FinishRestore {
        token: explicit,
        explicit: true,
    });
    assert_eq!(s.result, Some(false));
    let s = s.state.apply(FinishSelection {
        token: selection,
        applied: true,
    });
    assert!(s.can_checkpoint);
}
#[test]
fn passive_restore_does_not_checkpoint_until_transport_changes() {
    use p::GateAction::*;
    let s = p::RestoreGate::default().apply(FinishRestore {
        token: 0,
        explicit: false,
    });
    assert!(!s.can_checkpoint);
    let s = s.state.apply(TransportChanged);
    assert!(s.can_checkpoint);
    let s = s.state.apply(Close);
    assert!(!s.can_checkpoint);
    assert_eq!(s.state.apply(BeginSelection).issued_token, None);
}
#[test]
fn skip_rewind_and_invalidation() {
    use p::SkipAction::*;
    let s = p::skip_apply(
        None,
        Next {
            from: 4,
            to: 1,
            position_ms: 8123,
        },
    );
    let s = p::skip_apply(
        s.state,
        Previous {
            current: 1,
            previous: 4,
            navigates: false,
        },
    );
    assert_eq!(s.position_ms, None);
    let s = p::skip_apply(
        s.state,
        Previous {
            current: 1,
            previous: 4,
            navigates: true,
        },
    );
    assert_eq!(s.position_ms, Some(8123));
    assert_eq!(s.state, None);
    let s = p::skip_apply(
        None,
        Next {
            from: 4,
            to: 1,
            position_ms: 8123,
        },
    );
    assert!(p::skip_apply(s.state, Invalidate).state.is_none());
}
#[test]
fn browsing_windows_and_exact_queue_title() {
    let plan = p::cal_browse(981, 100, 40);
    assert_eq!(plan.direct, 20);
    let all = (0..plan.direct)
        .chain(plan.groups.iter().flat_map(|g| g[0]..=g[1]))
        .collect::<Vec<_>>();
    assert_eq!(all, (0..981).collect::<Vec<_>>());
    assert_eq!(p::queue_initial(&[0, 2, 1], 2, 40), 0);
    assert_eq!(p::queue_page(&[0, 2, 1], 1, 2), vec![2, 1]);
    assert_eq!(
        p::infer_title(
            &["a".into()],
            &[p::NamedQueue {
                name: "Main".into(),
                ids: vec!["a".into()]
            }],
            &["a".into()]
        ),
        None
    );
}
#[test]
fn json_contract_and_malformed_request_errors() {
    let result = call("stable_track_id", br#"{"path":"Artist/song.flac"}"#).unwrap();
    assert_eq!(
        serde_json::from_slice::<String>(&result).unwrap(),
        lib::stable_track_id("Artist/song.flac").unwrap()
    );
    assert!(call("playlist", b"not json").is_err());
    assert!(call("unknown", b"{}").is_err());
    assert!(call("snapshot_decode", br#"{"root":"r","data":"%%%"}"#).is_err());
    assert_eq!(
        dispatch(
            "restore_gate",
            &json!({"state":null,"event":{"action":"status"}})
        )
        .unwrap()["canCheckpoint"],
        false
    );
}

#[test]
fn deterministic_shuffle_covers_every_item_and_pins_selected_first() {
    let a = p::shuffle_order(1000, 12345, None);
    assert_eq!(a, p::shuffle_order(1000, 12345, None));
    assert_ne!(a, p::shuffle_order(1000, 12346, None));
    assert!(p::valid_order(Some(&a), 1000).is_some());
    let pinned = p::shuffle_order(1000, 12345, Some(721));
    assert_eq!(pinned[0], 721);
    assert!(p::valid_order(Some(&pinned), 1000).is_some());
    let navigation = (0..999)
        .scan(pinned[0], |state, _| {
            *state = p::traverse(&pinned, *state, 1, 0, true).unwrap();
            Some(*state)
        })
        .collect::<Vec<_>>();
    assert_eq!(navigation, pinned[1..]);
    assert_eq!(p::traverse(&pinned, pinned[999], 1, 0, false), None);
    assert_eq!(p::traverse(&pinned, pinned[999], 1, 2, false), Some(721));
}
#[test]
fn previous_navigation_keeps_previous_rewind_and_repeat_semantics() {
    let order = vec![2, 0, 1];
    assert_eq!(p::traverse(&order, 0, 1, 1, false), Some(0));
    assert_eq!(p::traverse(&order, 0, 1, 1, true), Some(1));
    assert_eq!(p::traverse(&order, 2, -1, 0, true), None);
    assert_eq!(p::traverse(&order, 2, -1, 2, true), Some(1));
    assert_eq!(
        p::previous_navigation(&order, 0, 0, 9000, 3000, false),
        p::PreviousAction {
            index: 0,
            position_ms: 0,
            navigates: false
        }
    );
    assert_eq!(
        p::previous_navigation(&order, 0, 0, 1000, 3000, false),
        p::PreviousAction {
            index: 2,
            position_ms: 0,
            navigates: true
        }
    );
    assert_eq!(
        p::previous_navigation(&order, 0, 0, 9000, 3000, true),
        p::PreviousAction {
            index: 2,
            position_ms: 0,
            navigates: true
        }
    );
}
#[test]
fn native_index_reuses_policy_and_releases_handle() {
    let tracks = vec![
        track(
            "A.flac",
            "a",
            &[
                ("TITLE", &["Étoile"]),
                ("GENRE", &["Classical"]),
                ("RATING", &["3"]),
            ],
        ),
        track("B.flac", "b", &[]),
    ];
    let handle = local_music_core::search_index::create(&tracks).unwrap();
    assert_eq!(
        local_music_core::search_index::search(handle, "car", "etoile", false, false).unwrap(),
        lib::car_search(&tracks, "etoile")
    );
    assert_eq!(
        local_music_core::search_index::search(handle, "phone", "classical", true, false).unwrap(),
        lib::phone_filter(&tracks, "classical", true, false)
    );
    assert!(local_music_core::search_index::search(handle, "unknown", "", false, false).is_err());
    assert!(local_music_core::search_index::release(handle).unwrap());
    assert!(local_music_core::search_index::search(handle, "phone", "", false, false).is_err());
    assert!(!local_music_core::search_index::release(handle).unwrap());
}
#[test]
fn voice_search_prioritizes_exact_playlist_then_track_matches() {
    let tracks = vec![
        track("A.flac", "a", &[("TITLE", &["Main event"])]),
        track("B.flac", "b", &[("TITLE", &["Holiday"])]),
    ];
    let lists = vec![
        Playlist::new("Main", vec![1]),
        Playlist::new("Christmas", vec![0, 1]),
    ];
    assert_eq!(lib::voice_select(&tracks, &lists, "Main").members, vec![1]);
    assert_eq!(lib::voice_select(&tracks, &lists, "event").members, vec![0]);
    assert_eq!(
        lib::voice_select(&tracks, &lists, "christ").name,
        "Christmas"
    );
    assert_eq!(lib::voice_select(&tracks, &lists, " ").name, "Main");
}

#[test]
fn mono_artwork_is_separate_and_snapshot_v3_roundtrips() {
    let candidates = [
        art("lists/Main.png"),
        art("lists/main.MONO.PNG"),
        art("other/Main.mono.png"),
        art("lists/Main.mono.jpg"),
    ];
    assert_eq!(lib::playlist_art("lists/Main.m3u", &candidates), Some(0));
    assert_eq!(
        lib::playlist_mono_art("lists/Main.m3u", &candidates),
        Some(1)
    );
    assert_eq!(lib::playlist_mono_art("lists/Other.m3u", &candidates), None);
    assert_eq!(lib::playlist_mono_art("lists/Main.flac", &candidates), None);
    let mut list = Playlist::new("Main", vec![]);
    list.artwork = Some(candidates[0].clone());
    list.mono_artwork = Some(candidates[1].clone());
    let snap = Snapshot {
        tracks: vec![],
        lists: vec![list],
        errors: vec![],
    };
    let bytes = snapshot::encode("root", &snap).unwrap();
    assert_eq!(i32::from_be_bytes(bytes[..4].try_into().unwrap()), 3);
    assert_eq!(snapshot::decode(&bytes, "root").unwrap(), snap);
}

fn ogg_page(sequence: u32, flags: u8, granule: u64, lacing: &[u8], data: &[u8]) -> Vec<u8> {
    assert_eq!(
        lacing.iter().map(|&n| n as usize).sum::<usize>(),
        data.len()
    );
    let mut page = b"OggS".to_vec();
    page.extend_from_slice(&[0, flags]);
    page.extend_from_slice(&granule.to_le_bytes());
    page.extend_from_slice(&123u32.to_le_bytes());
    page.extend_from_slice(&sequence.to_le_bytes());
    page.extend_from_slice(&[0; 4]); // checksum is irrelevant to metadata parsing
    page.push(lacing.len() as u8);
    page.extend_from_slice(lacing);
    page.extend_from_slice(data);
    page
}
fn synthetic_opus() -> Vec<u8> {
    let mut head = b"OpusHead".to_vec();
    head.extend_from_slice(&[1, 2]);
    head.extend_from_slice(&312u16.to_le_bytes());
    head.extend_from_slice(&48_000u32.to_le_bytes());
    head.extend_from_slice(&[0, 0, 0]);
    let mut tags = b"OpusTags".to_vec();
    let large = format!("METADATA_BLOCK_PICTURE={}", "a".repeat(300));
    tags.extend_from_slice(&comments(&[
        "TITLE=Test",
        "RATING=3",
        "VIDEOS=[]",
        "SEASON=Christmas",
        &large,
    ]));
    let mut data = ogg_page(0, 2, 0, &[19], &head);
    data.extend_from_slice(&ogg_page(1, 0, 0, &[255], &tags[..255]));
    data.extend_from_slice(&ogg_page(
        2,
        1,
        0,
        &[(tags.len() - 255) as u8],
        &tags[255..],
    ));
    data.extend_from_slice(&ogg_page(3, 4, 96_312, &[4], &[1, 2, 3, 4]));
    data
}
#[test]
fn opus_reads_continued_comments_and_uses_granule_minus_preskip() {
    let file = synthetic_opus();
    let (tags, duration) = opus::read_opus(&mut Reader(file.as_slice())).unwrap();
    assert_eq!(duration, 2000);
    assert_eq!(tags["TITLE"], vec!["Test"]);
    assert_eq!(tags["RATING"], vec!["3"]);
    assert_eq!(tags["VIDEOS"], vec!["[]"]);
    assert_eq!(tags["SEASON"], vec!["Christmas"]);
    assert!(!tags.contains_key("METADATA_BLOCK_PICTURE"));
}
#[test]
fn opus_rejects_non_ogg_truncation_and_bad_continuation() {
    assert!(opus::read_opus(&mut Reader(&b"bad!"[..])).is_err());
    let mut file = synthetic_opus();
    file.pop();
    assert!(opus::read_opus(&mut Reader(file.as_slice())).is_err());
    let mut file = synthetic_opus();
    file[28 + 19 + 5] = 1;
    assert!(opus::read_opus(&mut Reader(file.as_slice())).is_err());
}

#[test]
fn reads_id3_custom_text_versions_and_stops_before_audio() {
    use local_music_core::{flac::Reader, id3_metadata};
    use std::io::Cursor;
    fn syncsafe(n: usize) -> [u8; 4] {
        [
            (n >> 21) as u8 & 127,
            (n >> 14) as u8 & 127,
            (n >> 7) as u8 & 127,
            n as u8 & 127,
        ]
    }
    let videos = r#"[{"kind":"music","url":"https://youtu.be/AbCd_123-45"}]"#;
    for version in [3u8, 4] {
        let mut frames = Vec::new();
        for (key, value) in [
            ("videos", videos),
            ("RATING", "4"),
            ("ADDED", "2026-12-31"),
            ("MOOD", if version == 4 { "epic\0sad" } else { "epic" }),
        ] {
            let body = if version == 3 {
                let mut b = vec![1, 0xff, 0xfe];
                for c in key.encode_utf16() {
                    b.extend(c.to_le_bytes());
                }
                b.extend([0, 0, 0xff, 0xfe]);
                for c in value.encode_utf16() {
                    b.extend(c.to_le_bytes());
                }
                b
            } else {
                let mut b = vec![3];
                b.extend(key.as_bytes());
                b.push(0);
                b.extend(value.as_bytes());
                b
            };
            frames.extend(b"TXXX");
            frames.extend(if version == 3 {
                (body.len() as u32).to_be_bytes()
            } else {
                syncsafe(body.len())
            });
            frames.extend([0, 0]);
            frames.extend(body);
        }
        let mut bytes = vec![b'I', b'D', b'3', version, 0, 0];
        bytes.extend(syncsafe(frames.len()));
        bytes.extend(frames);
        let tag_end = bytes.len() as u64;
        bytes.extend(b"not parsed");
        let mut input = Reader(Cursor::new(&bytes));
        let tags = id3_metadata::read_id3(&mut input).unwrap();
        assert_eq!(tags["VIDEOS"], [videos]);
        assert_eq!(tags["RATING"], ["4"]);
        assert_eq!(tags["ADDED"], ["2026-12-31"]);
        assert_eq!(
            tags["MOOD"],
            if version == 4 {
                vec!["epic", "sad"]
            } else {
                vec!["epic"]
            }
        );
        assert_eq!(input.0.position(), tag_end);
        assert!(
            id3_metadata::read_id3(&mut Reader(Cursor::new(&bytes[..tag_end as usize - 1])))
                .is_err()
        );
    }
    assert!(
        id3_metadata::read_id3(&mut Reader(Cursor::new(b"ID3\x04\0\0\x7f\x7f\x7f\x7f"))).is_err()
    );
    assert!(
        id3_metadata::read_id3(&mut Reader(Cursor::new(b"untagged MP3 data")))
            .unwrap()
            .is_empty()
    );
}
