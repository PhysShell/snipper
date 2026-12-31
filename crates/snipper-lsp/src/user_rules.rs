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
    /// The folder state whose last read failed; it is read again on every call.
    failed_read: Option<Fingerprint>,
    loaded: LoadedPacks,
}

impl UserPackCache {
    /// Returns the current rules and whether they changed in this call, so are worth reporting.
    pub(crate) fn refresh(&mut self, folder: &Path) -> (&LoadedPacks, bool) {
        let fingerprint = fingerprint(folder);
        if self.fingerprint.as_ref() == Some(&fingerprint) {
            return (&self.loaded, false);
        }
        let (loaded, read_failed) = load_packs(&fingerprint);
        let same_failed_read = self.failed_read.as_ref() == Some(&fingerprint)
            && loaded.problems == self.loaded.problems
            && loaded.rules.len() == self.loaded.rules.len();
        self.loaded = loaded;
        // A pack that could not be read (for example, locked while being saved) is tried
        // again on the next call: its size and time will not change once it is readable.
        if read_failed {
            self.fingerprint = None;
            self.failed_read = Some(fingerprint);
        } else {
            self.fingerprint = Some(fingerprint);
            self.failed_read = None;
        }
        (&self.loaded, !same_failed_read)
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

/// Reads every pack; the flag is set when a pack could not be read at all.
fn load_packs(fingerprint: &Fingerprint) -> (LoadedPacks, bool) {
    let mut loaded = LoadedPacks::default();
    let mut read_failed = false;
    for (path, _, _) in fingerprint {
        let raw = match std::fs::read_to_string(path) {
            Ok(raw) => raw,
            Err(error) => {
                read_failed = true;
                loaded.problems.push(format!("{}: {error}", path.display()));
                continue;
            }
        };
        match parse_rule_pack(&raw) {
            Ok(rules) => loaded.rules.extend(rules),
            Err(problem) => loaded
                .problems
                .push(format!("{}: {problem}", path.display())),
        }
    }
    (loaded, read_failed)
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

    #[cfg(windows)]
    #[test]
    fn rereads_a_pack_that_was_locked_while_unchanged() {
        use std::os::windows::fs::OpenOptionsExt;

        let folder = scratch_folder("locked");
        let pack = folder.join("mine.toml");
        std::fs::write(&pack, PACK).unwrap();
        let lock = std::fs::OpenOptions::new()
            .read(true)
            .share_mode(0)
            .open(&pack)
            .unwrap();
        let mut cache = UserPackCache::default();
        let (locked, first_report) = cache.refresh(&folder);
        assert!(first_report);
        assert!(locked.rules.is_empty());
        assert_eq!(locked.problems.len(), 1);
        let (_, reported_again) = cache.refresh(&folder);
        assert!(!reported_again);
        drop(lock);

        let (loaded, changed) = cache.refresh(&folder);

        assert!(changed);
        assert_eq!(loaded.rules.len(), 1);
        assert_eq!(loaded.problems, Vec::<String>::new());
        std::fs::remove_dir_all(&folder).unwrap();
    }
}
