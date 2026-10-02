#!/usr/bin/env python3
"""Runs the shell steps of release.yml that handle the version against a throwaway repo, with `gh` stubbed:
the CHANGELOG check, the release-notes step and the release-creation flags. Not run in CI; run it after editing
release.yml:  python3 .github/scripts/test-release-workflow.py"""
import os, pathlib, subprocess, sys, tempfile, textwrap, yaml

root = pathlib.Path(__file__).resolve().parents[2]
wf = yaml.safe_load((root / ".github/workflows/release.yml").read_text())
# PyYAML reads the key `on` as True.
triggers = wf.get("on", wf.get(True))["push"]["tags"]
assert triggers == ["v[0-9]+.[0-9]+.[0-9]+", "v[0-9]+.[0-9]+.[0-9]+-*"], triggers
assert {"version", "build-windows", "build-linux", "build-macos", "publish-release"} <= set(wf["jobs"])
for job in ("build-windows", "build-linux", "build-macos", "publish-release"):
    assert "version" in wf["jobs"][job]["needs"] or wf["jobs"][job]["needs"] == "version", job

def step(job, name):
    return next(s for s in wf["jobs"][job]["steps"] if s.get("name") == name)

changelog_step = step("version", "Require a CHANGELOG entry for this version")
notes_step = step("publish-release", "Build release notes from CHANGELOG.md")
release_step = step("publish-release", "Create draft GitHub release")
public_step = step("publish-release", "Create draft public GitHub release")
steps = [x.get("name") for x in wf["jobs"]["publish-release"]["steps"]]
assert steps.index(public_step["name"]) < steps.index(release_step["name"]), "public draft must come first"
assert public_step["env"]["GH_TOKEN"] == "${{ secrets.PUBLIC_RELEASE_TOKEN }}", public_step["env"]
assert release_step["env"]["GH_TOKEN"] == "${{ github.token }}", release_step["env"]

CHANGELOG = textwrap.dedent("""\
    # Changelog

    ## [4.2.0] - Unreleased

    - the 4.2.0 notes

    ## [4.1.1-rc.1] - 2026-10-03

    - the rc.1 own notes

    ## [4.1.0] - 2026-10-02

    - the 4.1.0 notes
    """)

def run(script, env, cwd, extra_path=None):
    full = {**os.environ, **env}
    if extra_path:
        full["PATH"] = f"{extra_path}:{full['PATH']}"
    return subprocess.run(["bash", "-e", "-c", script], cwd=cwd, env=full, capture_output=True, text=True)

def versions(tag):
    out = subprocess.run(["bash", str(root / ".github/scripts/release-version.sh"), tag], capture_output=True, text=True, check=True).stdout
    return dict(line.split("=", 1) for line in out.splitlines())

failures = []
def check(cond, what):
    if not cond:
        failures.append(what)

with tempfile.TemporaryDirectory() as tmp:
    repo = pathlib.Path(tmp)
    (repo / "CHANGELOG.md").write_text(CHANGELOG)
    git = lambda *a: subprocess.run(["git", *a], cwd=repo, check=True, capture_output=True)
    git("init", "-q"); git("config", "user.email", "t@t"); git("config", "user.name", "t")
    git("add", "."); git("commit", "-qm", "x")
    for t in ("v4.0.0", "v4.1.0", "v4.1.1-rc.1"):
        git("tag", t)
    stub = repo / "stub"; stub.mkdir()
    (stub / "gh").write_text('#!/usr/bin/env bash\nprintf "%s\\n" "$@" > "$GH_ARGS_FILE"\n'); (stub / "gh").chmod(0o755)

    def changelog_ok(tag):
        v = versions(tag)
        r = run(changelog_step["run"], {"GITHUB_REF_NAME": tag, "NUMERIC": v["numeric"], "PRERELEASE": v["prerelease"]}, repo)
        return r.returncode == 0

    check(changelog_ok("v4.1.0"), "stable with its section passes")
    check(not changelog_ok("v4.3.0"), "stable without a section fails")
    check(changelog_ok("v4.1.1-rc.1"), "pre-release with its own section passes")
    check(changelog_ok("v4.2.0-rc.1"), "pre-release falls back to the base section")
    check(changelog_ok("v4.2.0-beta.3"), "pre-release falls back to the base section (beta)")
    check(not changelog_ok("v4.5.0-rc.1"), "pre-release with neither section fails")
    check(not changelog_ok("v4.3.0"), "a stable tag does not use the fallback")

    def notes(tag):
        v = versions(tag)
        env = {"GITHUB_REF_NAME": tag, "GITHUB_REPOSITORY": "o/r", "VERSION": v["version"], "NUMERIC": v["numeric"], "PRERELEASE": v["prerelease"]}
        r = run(notes_step["run"], env, repo)
        check(r.returncode == 0, f"notes step runs for {tag}: {r.stderr}")
        return (repo / "release-notes.md").read_text()

    n = notes("v4.1.0")
    pn = (repo / "release-notes-public.md").read_text()
    check("the 4.1.0 notes" in pn and "compare" not in pn, f"public notes have no compare link: {pn!r}")
    check("the 4.1.0 notes" in n and "compare/v4.0.0...v4.1.0" in n, f"stable notes and compare link: {n!r}")
    n = notes("v4.1.1-rc.1")
    check("the rc.1 own notes" in n and "compare/v4.1.0...v4.1.1-rc.1" in n, f"rc own section, previous is the last stable: {n!r}")
    n = notes("v4.2.0-rc.2")
    check("the 4.2.0 notes" in n and "rc.1 own" not in n, f"rc without own section uses the base section: {n!r}")
    # A stable tag must never use an rc tag as its previous tag.
    git("tag", "v4.2.0")
    n = notes("v4.2.0")
    check("compare/v4.1.0...v4.2.0" in n, f"stable link skips rc tags: {n!r}")

    def release_args(tag):
        v = versions(tag)
        argsfile = repo / "gh-args"
        (repo / "artifacts").mkdir(exist_ok=True); (repo / "artifacts/a.zip").write_text("x")
        script = release_step["run"].replace("${{ github.ref_name }}", tag)
        r = run(script, {"PRERELEASE": v["prerelease"], "GH_ARGS_FILE": str(argsfile), "GH_TOKEN": "x"}, repo, str(stub))
        check(r.returncode == 0, f"release step runs for {tag}: {r.stderr}")
        return argsfile.read_text().split()

    stable = release_args("v4.2.0")
    check("--prerelease" not in stable and "--draft" in stable, f"stable release has no --prerelease: {stable}")
    pre = release_args("v4.2.0-rc.1")
    check("--prerelease" in pre and "--draft" in pre, f"pre-release has --prerelease and --draft: {pre}")
    # Stable args are exactly the old command (modulo nothing added).
    check(stable == ["release", "create", "v4.2.0", "artifacts/a.zip", "--title", "AvaDM", "v4.2.0", "--draft", "--notes-file", "release-notes.md"],
          f"stable gh arguments are unchanged: {stable}")

    def public_run(tag, token="x"):
        v = versions(tag)
        argsfile = repo / "gh-args-public"
        argsfile.unlink(missing_ok=True)
        notes(tag)
        script = public_step["run"].replace("${{ github.ref_name }}", tag)
        r = run(script, {"PRERELEASE": v["prerelease"], "GH_ARGS_FILE": str(argsfile), "GH_TOKEN": token}, repo, str(stub))
        return r, (argsfile.read_text().split() if argsfile.exists() else None)

    r, a = public_run("v4.2.0")
    check(r.returncode == 0 and a is not None, f"public release step runs: {r.stderr}")
    check(a[:3] == ["release", "create", "v4.2.0"] and "--draft" in a and "--prerelease" not in a, f"public stable args: {a}")
    check(a[a.index("--repo") + 1] == "AvaDM-org/AvaDM" and a[a.index("--target") + 1] == "main", f"public repo and target: {a}")
    check(a[a.index("--notes-file") + 1] == "release-notes-public.md", f"public notes file: {a}")
    r, a = public_run("v4.2.0-rc.1")
    check("--prerelease" in a and "--draft" in a, f"public pre-release args: {a}")
    r, a = public_run("v4.2.0", token="")
    check(r.returncode != 0 and a is None and "PUBLIC_RELEASE_TOKEN" in r.stdout, f"missing token fails before gh runs: {r.stdout!r} {a}")

if failures:
    print("\n".join("FAIL " + f for f in failures)); sys.exit(1)
print("release workflow: all checks passed")
