//! End-to-end LSP smoke tests using a minimal client fixture.
//!
//! Each test starts the `snipper-lsp` binary over stdio and drives a
//! request sequence against it.

use std::io::{BufRead, BufReader, Write};
use std::process::{Child, ChildStdin, Command, Stdio};

fn write_msg(w: &mut impl Write, body: &str) {
    write!(w, "Content-Length: {}\r\n\r\n{}", body.len(), body).unwrap();
    w.flush().unwrap();
}

fn read_msg(r: &mut impl BufRead) -> serde_json::Value {
    let mut content_length = 0usize;
    loop {
        let mut line = String::new();
        r.read_line(&mut line).unwrap();
        let trimmed = line.trim();
        if trimmed.is_empty() {
            break;
        }
        if let Some(v) = trimmed.strip_prefix("Content-Length: ") {
            content_length = v.parse().unwrap();
        }
    }
    let mut body = vec![0u8; content_length];
    r.read_exact(&mut body).unwrap();
    serde_json::from_slice(&body).unwrap()
}

/// Read messages until we find the response whose `id` matches `req_id`.
/// Notifications (no `id` field) are silently skipped.
fn read_response(r: &mut impl BufRead, req_id: u64) -> serde_json::Value {
    loop {
        let msg = read_msg(r);
        if msg.get("id").and_then(serde_json::Value::as_u64) == Some(req_id) {
            return msg;
        }
    }
}

/// Spawn snipper-lsp, send initialize + initialized + didOpen for a C# fixture.
///
/// Returns `(stdin, stdout_reader, child)`. The caller must send shutdown + exit
/// and wait on `child` after the test body.
fn start_server(
    source: &str,
    uri: &str,
) -> (ChildStdin, BufReader<std::process::ChildStdout>, Child) {
    start_server_with(source, uri, &serde_json::Value::Null).0
}

/// Like [`start_server`], with `initializationOptions`; also returns the initialize result.
fn start_server_with(
    source: &str,
    uri: &str,
    initialization_options: &serde_json::Value,
) -> (
    (ChildStdin, BufReader<std::process::ChildStdout>, Child),
    serde_json::Value,
) {
    start_server_in(
        &std::env::current_dir().unwrap(),
        source,
        uri,
        initialization_options,
    )
}

/// Like [`start_server_with`], with the server started in `working_dir`.
fn start_server_in(
    working_dir: &std::path::Path,
    source: &str,
    uri: &str,
    initialization_options: &serde_json::Value,
) -> (
    (ChildStdin, BufReader<std::process::ChildStdout>, Child),
    serde_json::Value,
) {
    let mut child = Command::new(env!("CARGO_BIN_EXE_snipper-lsp"))
        .current_dir(working_dir)
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .spawn()
        .expect("snipper-lsp binary starts");

    let mut stdin = child.stdin.take().unwrap();
    let mut stdout = BufReader::new(child.stdout.take().unwrap());

    write_msg(
        &mut stdin,
        &serde_json::json!({
            "jsonrpc": "2.0",
            "id": 1,
            "method": "initialize",
            "params": {
                "processId": null,
                "rootUri": null,
                "capabilities": {},
                "initializationOptions": initialization_options
            }
        })
        .to_string(),
    );
    let resp = read_response(&mut stdout, 1);
    assert!(resp["result"]["capabilities"].is_object(), "initialize ok");

    write_msg(
        &mut stdin,
        &serde_json::json!({"jsonrpc":"2.0","method":"initialized","params":{}}).to_string(),
    );

    write_msg(
        &mut stdin,
        &serde_json::json!({
            "jsonrpc": "2.0",
            "method": "textDocument/didOpen",
            "params": {
                "textDocument": {
                    "uri": uri,
                    "languageId": "csharp",
                    "version": 1,
                    "text": source
                }
            }
        })
        .to_string(),
    );

    ((stdin, stdout, child), resp["result"].clone())
}

fn shutdown_server(
    mut stdin: ChildStdin,
    stdout: &mut BufReader<std::process::ChildStdout>,
    id: u64,
    child: &mut Child,
) {
    write_msg(
        &mut stdin,
        &serde_json::json!({"jsonrpc":"2.0","id":id,"method":"shutdown","params":null}).to_string(),
    );
    let _ = read_response(stdout, id);
    write_msg(
        &mut stdin,
        &serde_json::json!({"jsonrpc":"2.0","method":"exit","params":null}).to_string(),
    );
    drop(stdin);
    child.wait().expect("snipper-lsp exits cleanly");
}

/// Typing `users.fod` must return a `FirstOrDefault()` completion item.
#[test]
fn lsp_completion_smoke() {
    let (mut stdin, mut stdout, mut child) = start_server("var y = users.fod;", "file:///test.cs");

    write_msg(
        &mut stdin,
        &serde_json::json!({
            "jsonrpc": "2.0",
            "id": 2,
            "method": "textDocument/completion",
            "params": {
                "textDocument": { "uri": "file:///test.cs" },
                "position": { "line": 0, "character": 17 }
            }
        })
        .to_string(),
    );
    let resp = read_response(&mut stdout, 2);

    let items = resp["result"].as_array().expect("completion returns array");
    assert!(!items.is_empty(), "at least one completion item");
    let labels: Vec<&str> = items.iter().filter_map(|i| i["label"].as_str()).collect();
    assert!(
        labels.iter().any(|l| l.contains("FirstOrDefault")),
        "fod → FirstOrDefault must appear; got: {labels:?}"
    );

    shutdown_server(stdin, &mut stdout, 3, &mut child);
}

/// After `didClose` the server no longer knows the document, so it has nothing to complete.
#[test]
fn lsp_closed_document_is_forgotten() {
    let (mut stdin, mut stdout, mut child) =
        start_server("var y = users.fod;", "file:///closed.cs");
    write_msg(
        &mut stdin,
        &serde_json::json!({
            "jsonrpc": "2.0",
            "method": "textDocument/didClose",
            "params": { "textDocument": { "uri": "file:///closed.cs" } }
        })
        .to_string(),
    );
    write_msg(
        &mut stdin,
        &serde_json::json!({
            "jsonrpc": "2.0",
            "id": 2,
            "method": "textDocument/completion",
            "params": {
                "textDocument": { "uri": "file:///closed.cs" },
                "position": { "line": 0, "character": 17 }
            }
        })
        .to_string(),
    );

    let resp = read_response(&mut stdout, 2);

    assert_eq!(resp["result"], serde_json::Value::Null);
    shutdown_server(stdin, &mut stdout, 3, &mut child);
}

/// `workspace/executeCommand` for a built-in command must return a snippet body
/// string containing tabstop placeholders — never `null`.
#[test]
fn lsp_execute_command_returns_body() {
    let (mut stdin, mut stdout, mut child) = start_server("", "file:///scaffold.cs");

    write_msg(
        &mut stdin,
        &serde_json::json!({
            "jsonrpc": "2.0",
            "id": 2,
            "method": "workspace/executeCommand",
            "params": {
                "command": "snipper.scaffoldConstructor",
                "arguments": [{
                    "textDocument": { "uri": "file:///scaffold.cs" },
                    "position": { "line": 0, "character": 0 }
                }]
            }
        })
        .to_string(),
    );
    let resp = read_response(&mut stdout, 2);

    let body = resp["result"]
        .as_str()
        .expect("executeCommand result must be a string, not null");
    assert!(
        body.contains("${1:"),
        "body must contain tabstop placeholders; got: {body:?}"
    );
    assert!(
        body.contains("$0"),
        "body must contain final cursor tabstop; got: {body:?}"
    );

    shutdown_server(stdin, &mut stdout, 3, &mut child);
}

fn completion_labels(
    stdin: &mut ChildStdin,
    stdout: &mut BufReader<std::process::ChildStdout>,
    uri: &str,
    character: u32,
    id: u64,
) -> Vec<String> {
    write_msg(
        stdin,
        &serde_json::json!({
            "jsonrpc": "2.0",
            "id": id,
            "method": "textDocument/completion",
            "params": {
                "textDocument": { "uri": uri },
                "position": { "line": 0, "character": character }
            }
        })
        .to_string(),
    );
    let resp = read_response(stdout, id);
    resp["result"]
        .as_array()
        .expect("completion returns array")
        .iter()
        .filter_map(|i| i["label"].as_str().map(str::to_owned))
        .collect()
}

fn user_pack(label: &str) -> String {
    format!(
        "[[rules]]\ntype = \"prefix\"\ntrigger = \"hello\"\nlabel = \"{label}\"\nbody = \"Console.WriteLine(\\\"hello\\\");$0\"\n"
    )
}

/// A prefix rule in `<userSnippetsDir>/csharp/*.toml` is offered, and an edit
/// of that file is picked up by the running server.
#[test]
fn lsp_completion_offers_user_rules_and_rereads_them() {
    let folder = std::env::temp_dir().join(format!("snipper-smoke-user-{}", std::process::id()));
    let _ = std::fs::remove_dir_all(&folder);
    std::fs::create_dir_all(folder.join("csharp")).unwrap();
    std::fs::write(
        folder.join("csharp").join("mine.toml"),
        user_pack("Hello snippet"),
    )
    .unwrap();

    let ((mut stdin, mut stdout, mut child), _) = start_server_with(
        "hello",
        "file:///user.cs",
        &serde_json::json!({ "userSnippetsDir": folder }),
    );

    let first = completion_labels(&mut stdin, &mut stdout, "file:///user.cs", 5, 2);
    assert!(
        first.iter().any(|l| l == "Hello snippet"),
        "user rule must be offered; got: {first:?}"
    );

    std::fs::write(
        folder.join("csharp").join("mine.toml"),
        user_pack("Hello again"),
    )
    .unwrap();
    let second = completion_labels(&mut stdin, &mut stdout, "file:///user.cs", 5, 3);
    assert!(
        second.iter().any(|l| l == "Hello again") && !second.iter().any(|l| l == "Hello snippet"),
        "edited user rule must replace the old one; got: {second:?}"
    );

    shutdown_server(stdin, &mut stdout, 4, &mut child);
    std::fs::remove_dir_all(&folder).unwrap();
}

/// With `completion: false` the server leaves completion to the client and
/// keeps its other capabilities.
#[test]
fn lsp_completion_can_be_left_to_the_client() {
    let ((stdin, mut stdout, mut child), result) = start_server_with(
        "",
        "file:///plain.cs",
        &serde_json::json!({ "completion": false }),
    );

    assert!(
        result["capabilities"]["completionProvider"].is_null(),
        "completionProvider must be absent; got: {}",
        result["capabilities"]
    );
    assert_eq!(
        result["capabilities"]["codeActionProvider"],
        serde_json::json!(true)
    );

    shutdown_server(stdin, &mut stdout, 2, &mut child);
}

/// An empty `userSnippetsDir` means no user folder, not the server's working directory.
#[test]
fn lsp_empty_user_folder_does_not_read_the_working_directory() {
    let working_dir =
        std::env::temp_dir().join(format!("snipper-smoke-cwd-{}", std::process::id()));
    let _ = std::fs::remove_dir_all(&working_dir);
    std::fs::create_dir_all(working_dir.join("csharp")).unwrap();
    std::fs::write(
        working_dir.join("csharp").join("planted.toml"),
        user_pack("Planted snippet"),
    )
    .unwrap();

    let ((mut stdin, mut stdout, mut child), _) = start_server_in(
        &working_dir,
        "hello",
        "file:///user.cs",
        &serde_json::json!({ "userSnippetsDir": "" }),
    );
    let labels = completion_labels(&mut stdin, &mut stdout, "file:///user.cs", 5, 2);

    assert!(
        !labels.iter().any(|l| l == "Planted snippet"),
        "a pack in the working directory must not be read; got: {labels:?}"
    );
    shutdown_server(stdin, &mut stdout, 3, &mut child);
    std::fs::remove_dir_all(&working_dir).unwrap();
}
