//! User rule packs: `<dir>/<language>/*.toml`, re-read when a file changes.

use std::path::{Path, PathBuf};
use std::time::SystemTime;

use snippercore::{parse_rule_pack, Rule};

/// What identifies the state of one language folder: every pack's path, size and modification time.
type Fingerprint = Vec<(PathBuf, u64, Option<SystemTime>)>;

/// Rules read from one language folder, with the problems found in it.
#[derive(Debug, Default)]
pub(crate) struct LoadedPacks {
    pub(crate) rules: Vec<Rule>,
    /// One line per pack that could not be used; such a pack contributes no rules.
    pub(crate) problems: Vec<String>,
}

/// Caches the packs of one language folder until a pack is added, removed or changed.
#[derive(Debug, Default)]
pub(crate) struct UserPackCache {
    fingerprint: Option<Fingerprint>,
    loaded: LoadedPacks,
}

impl UserPackCache {
    /// Returns the current rules and whether they were re-read by this call.
    pub(crate) fn refresh(&mut self, folder: &Path) -> (&LoadedPacks, bool) {
        let fingerprint = fingerprint(folder);
        let changed = self.fingerprint.as_ref() != Some(&fingerprint);
        if changed {
            self.loaded = load_packs(&fingerprint);
            self.fingerprint = Some(fingerprint);
        }
        (&self.loaded, changed)
    }
}

fn fingerprint(folder: &Path) -> Fingerprint {
    let Ok(entries) = std::fs::read_dir(folder) else {
        return Vec::new();
    };
    let mut packs: Fingerprint = entries
        .filter_map(Result::ok)
        .map(|entry| entry.path())
        .filter(|path| {
            path.extension()
                .is_some_and(|ext| ext.eq_ignore_ascii_case("toml"))
        })
        .filter_map(|path| {
            let metadata = std::fs::metadata(&path).ok()?;
            metadata
                .is_file()
                .then(|| (path, metadata.len(), metadata.modified().ok()))
        })
        .collect();
    packs.sort();
    packs
}

fn load_packs(fingerprint: &Fingerprint) -> LoadedPacks {
    let mut loaded = LoadedPacks::default();
    for (path, _, _) in fingerprint {
        let parsed = std::fs::read_to_string(path)
            .map_err(|e| e.to_string())
            .and_then(|raw| parse_rule_pack(&raw).map_err(|e| e.to_string()));
        match parsed {
            Ok(rules) => loaded.rules.extend(rules),
            Err(problem) => loaded
                .problems
                .push(format!("{}: {problem}", path.display())),
        }
    }
    loaded
}

#[cfg(test)]
mod tests {
    use super::*;

    fn scratch_folder(name: &str) -> PathBuf {
        let folder =
            std::env::temp_dir().join(format!("snipper-user-rules-{name}-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&folder);
        std::fs::create_dir_all(&folder).unwrap();
        folder
    }

    const PACK: &str = "[[rules]]\ntype = \"prefix\"\ntrigger = \"cw\"\nlabel = \"cw\"\nbody = \"Console.WriteLine($0);\"\n";

    #[test]
    fn missing_folder_gives_no_rules() {
        let mut cache = UserPackCache::default();
        let (loaded, _) = cache.refresh(Path::new("Z:\\does\\not\\exist\\snipper"));
        assert!(loaded.rules.is_empty());
        assert_eq!(loaded.problems, Vec::<String>::new());
    }

    #[test]
    fn reads_toml_files_and_reports_broken_ones() {
        let folder = scratch_folder("read");
        std::fs::write(folder.join("good.toml"), PACK).unwrap();
        std::fs::write(folder.join("broken.toml"), "[[rules]\n").unwrap();
        std::fs::write(folder.join("notes.txt"), "not a pack").unwrap();

        let mut cache = UserPackCache::default();
        let (loaded, changed) = cache.refresh(&folder);

        assert!(changed);
        assert_eq!(loaded.rules.len(), 1);
        assert_eq!(loaded.rules[0].trigger, "cw");
        assert_eq!(loaded.problems.len(), 1);
        assert!(loaded.problems[0].contains("broken.toml"));
        std::fs::remove_dir_all(&folder).unwrap();
    }

    #[test]
    fn rereads_only_after_a_change() {
        let folder = scratch_folder("change");
        std::fs::write(folder.join("mine.toml"), PACK).unwrap();
        let mut cache = UserPackCache::default();
        assert!(cache.refresh(&folder).1);
        assert!(!cache.refresh(&folder).1);

        std::fs::write(folder.join("mine.toml"), PACK.replace("\"cw\"", "\"cwl\"")).unwrap();
        let (loaded, changed) = cache.refresh(&folder);

        assert!(changed);
        assert_eq!(loaded.rules[0].trigger, "cwl");
        std::fs::remove_dir_all(&folder).unwrap();
    }
}
