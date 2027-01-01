"""Inventory pinned upstream sources. A name match does not establish parity."""
import io
import os
from pathlib import Path
import re
import subprocess
import sys
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[2]
os.chdir(ROOT)
OUT = Path("artifacts/netty-parity-audit")
OUT.mkdir(parents=True, exist_ok=True)
sys.path.insert(0, str(OUT / "parser-deps"))
from tree_sitter import Language, Parser
import tree_sitter_java
import tree_sitter_c_sharp

JAVA = Parser(Language(tree_sitter_java.language()))
CS = Parser(Language(tree_sitter_c_sharp.language()))
PINS = {
    "netty": ("netty-4.2.21.Final", "6416031822ea659beb0a684b16f15680b9282c78"),
    "netty-tcnative": ("netty-tcnative-parent-2.0.85.Final", "d792098c968da2bdd85cb645a25c2c02e4ff8384"),
}


def git(repo, *args, data=None):
    return subprocess.check_output(["git", "-C", repo, *args], input=data)


def sources(name):
    tag, commit = PINS[name]
    repo = "../" + name
    if git(repo, "rev-parse", tag + "^{commit}").decode().strip() != commit:
        raise ValueError(tag)
    paths = git(repo, "ls-tree", "-r", "--name-only", tag).decode().splitlines()
    if name == "netty":
        refs = git(repo, "grep", "-ilE", "openssl|boringssl|tcnative|resumablex509",
                   tag, "--", "*.java", "*pom.xml").decode().splitlines()
        selected = {line.split(":", 1)[1] for line in refs}
        paths = [p for p in paths if p in selected or
                 (p.endswith(".java") and ("/ssl/" in p or "SocketSsl" in p))]
    request = "".join(f"{tag}:{p}\n" for p in paths).encode()
    stream = io.BytesIO(git(repo, "cat-file", "--batch", data=request))
    files = {}
    for path in paths:
        size = int(stream.readline().split()[-1])
        files[path] = stream.read(size)
        stream.read(1)
    return files


def members(parser, data):
    # Tree-sitter Java cannot parse type-use annotations on varargs.
    if parser is JAVA:
        data = data.replace(b"@Nullable ...", b"          ...")
    tree = parser.parse(data)
    if tree.root_node.has_error:
        raise ValueError(data[:120])
    stack = [(tree.root_node, "")]
    while stack:
        node, owner = stack.pop()
        if node.type in ("class_declaration", "enum_declaration", "interface_declaration",
                         "record_declaration", "struct_declaration"):
            owner = node.child_by_field_name("name").text.decode()
        if node.type in ("method_declaration", "constructor_declaration"):
            name = node.child_by_field_name("name").text.decode()
            args = node.child_by_field_name("parameters")
            arity = sum(c.type not in ("comment", "line_comment", "block_comment")
                        for c in args.named_children)
            # C# params arrays expose type and name directly on parameter_list.
            if parser is CS and args.child_by_field_name("name") is not None:
                arity = sum(c.type == "parameter" for c in args.named_children) + 1
            head = node.text[:args.start_byte - node.start_byte]
            kind = "method"
            if node.type == "constructor_declaration":
                name = ".ctor"
            elif re.search(rb"@(Test|ParameterizedTest|RepeatedTest|TestFactory|TestTemplate)\b", head):
                kind = "test"
            elif re.search(rb"\bnative\b", head):
                kind = "native"
            yield owner, name, arity, kind, node.start_point.row + 1
        stack.extend((c, owner) for c in reversed(node.named_children))


def source_type(owner):
    if owner in {"IApplicationProtocolAccessor", "IApplicationProtocolNegotiator", "IOpenSslApplicationProtocolNegotiator",
                 "ICertificateCallback", "ICertificateCompressionAlgo", "ICertificateRequestedCallback", "IOpenSslKeyMaterial",
                 "IAsyncSSLPrivateKeyMethod", "IOpenSslAsyncPrivateKeyMethod", "IOpenSslCertificateCompressionAlgorithm",
                 "IOpenSslCredential", "IOpenSslCredentialPointer",
                 "IOpenSslPrivateKeyMethod", "IOpenSslSession", "ISSLSessionCache"}:
        return owner[1:].lower()
    return owner.lower()


def key(owner, name, arity):
    return source_type(owner), name.lower(), arity


def save(path, rows):
    Path(path).write_bytes("".join("\t".join(map(str, row)) + "\n" for row in rows).encode())


def main():
    netty = sources("netty")
    native = sources("netty-tcnative")
    for pom in ("pom.xml", "bom/pom.xml"):
        version = ElementTree.fromstring(netty[pom]).findtext("{*}properties/{*}tcnative.version")
        if "netty-tcnative-parent-" + version != PINS["netty-tcnative"][0]:
            raise ValueError(pom)
    jni = {}
    for path, data in native.items():
        if path.endswith(".c"):
            for match in re.finditer(rb"TCN_IMPLEMENT_CALL\(\s*\w+\s*(?:/\*.*?\*/\s*)?,\s*(\w+)\s*,\s*(\w+)\s*\)", data):
                jni[tuple(x.decode() for x in match.groups())] = path + ":" + str(data.count(b"\n", 0, match.start()) + 1)
    cs = {}
    paths = git(".", "ls-files", "--cached", "--others", "--exclude-standard", "--", "*.cs").decode()
    for path in sorted(paths.splitlines()):
        if "/Ssl/" in path or "OpenSsl" in path:
            cs.setdefault(("/Tcnative/" in path, source_type(Path(path).stem)), []).append(path)
    summary = [("repository", "source", "declared", "tests", "native", "name_arity_hits", "candidate")]
    details = [("repository", "source", "line", "owner", "member", "arity", "kind", "JNI", "candidate")]
    for repo, files in (("netty", netty), ("netty-tcnative", native)):
        for path, data in files.items():
            methods = list(members(JAVA, data)) if path.endswith(".java") else []
            candidates = cs.get((repo == "netty-tcnative", Path(path).stem.lower()), []) if path.endswith(".java") else []
            matches = {}
            for candidate in candidates:
                for owner, name, count, _, line in members(CS, Path(candidate).read_bytes()):
                    matches.setdefault(key(owner, name, count), []).append(f"{candidate}:{line}")
            hits = 0
            for owner, name, count, kind, line in methods:
                match = matches.get(key(owner, name, count), [])
                hits += bool(match)
                bridge = jni.get((owner, name), "-") if kind == "native" else "-"
                details.append((repo, path, line, owner, name, count, kind, bridge, ",".join(match) or "-"))
            summary.append((repo, path, len(methods), sum(m[3] == "test" for m in methods),
                            sum(m[3] == "native" for m in methods), hits, ",".join(candidates) or "-"))
    bindings = [row for row in details[1:] if row[0] == "netty-tcnative" and row[6] == "native"]
    missing = [row for row in bindings if row[7] == "-"]
    if missing:
        raise ValueError(missing)
    save("docs/openssl-bindings.tsv", [details[0], *bindings])
    save("docs/openssl-parity.tsv", summary)
    save(OUT / "openssl-members.tsv", details)
    print(len(netty), len(native), len(details) - 1, [sum(r[i] for r in summary[1:]) for i in range(3, 6)])


if __name__ == "__main__":
    main()
