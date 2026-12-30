---
name: wayfarer-release
description: Publish a Wayfarer Wanderer release through the Release workflow, write its user-facing notes from git history, bring the README (version, downloads, features, pictures) up to a release, verify published downloads, deploy the website, or announce a release (the LinkedIn post, the tweet and the card PNG).
---

Work from the repository root on `main`. For notes alone, do the notes step. For a release, do every step: a release
request includes tagging, pushing and publication. The workflow and its checks are
[`.github/workflows/release.yml`](../../../.github/workflows/release.yml); the platform packages are built by
[`tools/package-release.py`](../../../tools/package-release.py).

## Version

A version is plain `X.Y.Z`: the workflow refuses a prerelease suffix. Set `<Version>` in `Directory.Build.props`; every
package, the Velopack feed and the macOS bundle take it from there. The tag is `vX.Y.Z`; the notes file has no `v`.

## Notes

Find the preceding published release with `gh release list` and confirm its tag is an ancestor:
`git merge-base --is-ancestor "$previous_tag" HEAD`. Read
`git log --no-merges --format='%h %s%n%b' "$previous_tag..HEAD"`. Inspect the diff behind any entry whose user-visible
effect is unclear. Combine related commits into one user-facing change, account for reverts, and leave out test,
refactor and release bookkeeping. Mention a known issue when evidence establishes its impact. Done means every commit in
the range is either reflected in a change or deliberately omitted.

Write the notes in `docs/releases/X.Y.Z.md` with the `wayfarer-copy` skill's voice. The file becomes the GitHub
release body verbatim when the workflow publishes; for a release already published, push the corrected file with
`gh release edit "v$version" --notes-file "docs/releases/$version.md"` so the two stay identical. Group changes under
short headings, name the downloads as [`docs/releases/0.1.0.md`](../../../docs/releases/0.1.0.md) does, and end with the comparison
link `https://github.com/kzagoris/wayfarer-wanderer/compare/$previous_tag...vX.Y.Z`, using the final tag so the notes
commit before the tag exists.

## What's New highlights

While writing the notes, select highlights from the same verified changes. Group related actions. Score each group
from 0 to 5 on everyday usefulness (35%), new capability (25%), visual clarity (20%), breadth of audience (15%)
and how easily a developer would miss it (5%). Take the two or three highest weighted totals that teach distinct
workflows. Use fewer when appropriate. For maintenance releases with nothing worth demonstrating, omit the manifest.

Write `docs/releases/X.Y.Z/highlights.json` following `docs/releases/0.6.3/highlights.json`. Give each item a short
task title and one or two sentences naming the action and what happens. Reuse scenarios in `tools/release-media.py`.
For a new feature, add a scenario to that table and capture its real control with `ReleasePictures.CaptureAsync`
in a headless UI test after asserting the expected state. Use neutral fixture data and crop relative to that control.

Use [What's New media](../../../docs/development.md#whats-new-media) for the frame sequence and inspection commands.
For each clip add `video` with the scenario's MP4 filename and allow the filename in `ReleaseVideo.Resolve`.
Leave it out for screenshots. Before the release commit run `python tools/release-media.py --prepare` then
`python tools/release-media.py --verify`. Rebuild and inspect the posters, both pane widths, clips, enlarged view
and offline fallback as described there. Commit the manifest with its generated hashes, posters and scenarios.
Keep the exact ignored MP4s and strips in `artifacts/release-media/X.Y.Z/` through publication. Never regenerate
on the tag. Use links.json there for tagged poster URLs and versioned MP4 links in the notes, README or site.
Reuse the poster for a fitting announcement card or attach the MP4 to the draft. Only use URLs for assets
that will ship. Leave the installer download table and the site's large screenshots for their existing purposes.

## README

Bring `README.md` up to the release before it is tagged, in the `wayfarer-copy` voice:

- **Version:** the "Latest release" line under the banner and the sentence above the Download table name `X.Y.Z` and
  link `docs/releases/X.Y.Z.md`; the tag link is `releases/tag/vX.Y.Z`. Set `version` in `site/data/product.yaml` too.
- **Downloads:** the table lists every platform file the Verify step names except the nupkg, feed, `SHA256SUMS` and
  `WayfarerWanderer-release.json`. The links use `releases/latest/download/<file>`, so they change only when a file is
  added, renamed or dropped.
- **Features:** a notes heading whose change a user would look for (a tool window, a dialog, a new kind of project)
  gets a Features section or a sentence in an existing one. Fix any sentence or FAQ answer the release makes stale (a
  "planned" that shipped, a list of starters or platforms). The same goes for `site/layouts/home.html`.
- **Pictures:** a section whose screen the release changed, or a new one, gets a fresh picture in `docs/readme/`.
  Render it headlessly as the `run-wayfarer` skill's Headless picture describes: a temporary `[AvaloniaFact]` that opens
  the real window or dialog on a fixture copy (`WorkspaceImportTests.Copy`, moved into a folder named for the fixture so
  the project tree says `maven`, not a temp name), sized like the existing picture (the main window 1600×975). Read
  each PNG before using it. Nothing private may show: give JDKs neutral names through `JdkRegistry`, and use a neutral
  location such as `D:\Projects` instead of a home or temp folder. Convert to WebP (Pillow, quality 90) under the old
  name, update the `alt` text to what the new picture shows, then delete the temporary test and any files it made.

Commit the version change, prepared highlights, notes and README together, then push `main`.

## Publish

Build Windows and Linux locally and only macOS in CI: CI minutes and watching runs cost far more than a local build.
`tools/package-release.py` packages both from Windows or from Linux; macOS needs `hdiutil` and `codesign`. Local preparation runs the capture tests.
Packaging checks each embedded manifest. The workflow also checks the version and portable start.

Run `git status --porcelain` (empty) and `git log -1 origin/main` (the release commit). Run `python tools/release-media.py --verify` again. Tag that exact commit and start
the macOS build:

```sh
git tag -a "v$version" -m "Wayfarer Wanderer $version" && git push origin "v$version"
gh workflow run release.yml --ref "v$version" -f target=osx-arm64
```

Wait for it in the background with `gh run watch "$run_id" --exit-status >/dev/null` and read only the result. Meanwhile,
on the clean tagged checkout, build each local target into its own folder under `artifacts/`:

```sh
python tools/package-release.py --rid win-x64 --output artifacts/rel-win/WayfarerWanderer-windows-x64.exe
python tools/package-release.py --rid linux-x64 --output artifacts/rel-linux/WayfarerWanderer-linux-x64.tar.gz
```

Collect the public files in one new folder: from `rel-win` the installer, `-portable.zip`, the `-full.nupkg` and
`releases.win-x64.json`; from `rel-linux` the AppImage and archive; and the macOS DMG and ZIP from
`gh run download "$run_id" -n package-osx-arm64 -D "$dir"`. Run the assembly check on those eight files. It validates the
feed, adds the declared clips and strips, writes and verifies `SHA256SUMS`, then writes the update manifest
`WayfarerWanderer-release.json` (through `tools/release-file.py`). Stop on any error. Publish the entire checked directory.

```sh
python tools/release-media.py --assemble "$dir"
gh release create "v$version" "$dir"/* --verify-tag --title "Wayfarer Wanderer $version" --notes-file "docs/releases/$version.md"
```

Only releases without videos can publish directly in CI (`-f target=all -f publish=true` on the tag) when no local
machine is available.

## Failure

Read the failed job with `gh run view "$run_id" --log-failed`. Fix the cause on `main` through the normal flow. While
the release is unpublished, the tag may move: ask the user before deleting it, then
`git push origin ":refs/tags/v$version"`, `git tag -d "v$version"`, and redo the publish step on the fixed commit. Once
a release is published, its tag stays; ship the fix as the next patch version.

## Verify

Download into a new empty directory outside the checkout and check it:

```sh
gh release download "v$version" --dir "$dir"
python tools/release-media.py --verify --downloads "$dir"
gh release view "v$version" --json isDraft,isPrerelease,isLatest,url,body
```

Done means the release is published as latest, not a draft or prerelease; every line of `SHA256SUMS` checks; the files
are exactly the installer, portable, Velopack and manifest set that the assemble job produces
(`WayfarerWanderer-windows-x64.exe`, `-windows-x64-portable.zip`, `-macos-arm64.dmg`, `-macos-arm64.zip`,
`-linux-x64.AppImage`, `-linux-x64.tar.gz`, `WayfarerWanderer-X.Y.Z-win-x64-full.nupkg`, `releases.win-x64.json`,
`SHA256SUMS`, `WayfarerWanderer-release.json`) plus exactly one MP4 and one `.frames.webp` per declared clip. Check
playback from a fresh session and compare the body with the notes file. The in-app updater reads
`WayfarerWanderer-release.json` first and uses these names (`src/WayfarerWanderer.App/Updates/Releases.cs`), so a
missing one breaks updates for that platform. Report the release URL.

## Site

Once the GitHub release is published and verified, deploy the website from `site/` so the live landing page serves the
new version and release links:

```sh
(cd site && npm run deploy)
```

This runs `hugo --minify && cf deploy ./public` using `site/cloudflare.config.ts`. Verify the live site at
`https://wayfarer-wanderer-ide.net` shows `X.Y.Z`.

## Announcement

After the release and site are live, draft a LinkedIn post, a tweet and one card PNG for both. Drafts only: the user
posts them.

**Pick the story first.** One change carries the post, the tweet and the card: the one a Java or Kotlin developer who has
never heard of Wayfarer would care about, stated as the problem it solves. The rest of the release stays in the notes.
If nothing in a release passes that test (a patch, a round of fixes), say so and draft only the tweet.

The reason is the record so far: the launch post (7 December 2026) opened with "I teach Java, and IntelliJ IDEA was
always too heavy for student laptops" and reached 18,531 impressions; the 0.6.0 post six days later opened with "🚀
Wayfarer Wanderer 0.6.0 just dropped" and a feature list, and had 138 after two days. A launch is news only once, so
don't expect its number again, but open like the first post. When the user shares figures for a later post, add them here.

**Voice.** Read `AGENTS.md`, `tweets.md` and the `social` and `humanizer` skills under `.agents/skills/` in the
`tweet-space` checkout (`../tweet-space`, or `~/tweet-space` on Windows). Write as the author does in `tweets.md`: first
person, direct, no hype, no em dashes, no emoji (the tweet may have one, below). Personal facts come from `tweets.md` or
the user; when the story needs one that is in neither (what a student said, how a class went), ask for it instead of
making it up.

**LinkedIn post**, 600 to 1,200 characters:

1. The first two lines, about 210 characters, are all a reader sees before "…more". They hold the problem or the
   experience and make sense without knowing the project. The product name, version and feature names come later.
2. What was built and how it behaves, in short paragraphs rather than a bulleted feature list.
3. One limit or rough edge, when the notes or `docs/todo.md` have one that matters to this story.
4. The version, that it is free and MIT-licensed, and one question that a reader could answer from their own work.

Give two openings for the user to choose between. The links go in the first comment. Suggest a slot from Tuesday to
Thursday morning, and being around to answer the first comments.

**Tweet:** the same story under 280 characters, with the links (`https://wayfarer-wanderer-ide.net` and the GitHub
release URL) in the first reply. It can have more energy and personality than the post, with a tasteful emoji or emoticon
where one fits naturally. Lead with a Java, Kotlin or JVM feature by name (the Swing, JavaFX and Compose designers, JVM
debugging, JUnit, refactoring) rather than a generic shell import from Passenger.

Put the post, each opening, the tweet, the first comment and the first reply in their own ` ```text ` blocks, never
Markdown blockquotes.

**Card PNG:** one headline beside one real screenshot of the app, tilted. The headline is readable at phone width.

- Copy [`card.html`](card.html) to `artifacts/release-X.Y.Z/card.html` and replace every `{{…}}`. The headline says what
  the reader can now do, in the `wayfarer-copy` voice: "Manage Docker Compose from your Java IDE", not a slogan. Break
  it with `<br>` into three to five lines of about 11 characters, so that none reaches the window. Leave the template's
  layout alone: feature bullets, extra panels and captions are what made the 0.5.0 and 0.6.0 cards unreadable in the feed.
- The screenshot shows the story's change in the running app: a picture from `docs/readme/` when one does, otherwise a
  new one rendered as the README step's Pictures describes. Never draw the UI in HTML. The card
  shows about the left 900 and top 800 pixels of a 1500×914 window, so set `--shot-width`, `--shot-left` and `--shot-up`
  to bring the part that matters there. The picture must fill the window: a 2304×1404 one does at the default width, a
  2304×1200 one needs `--shot-width: 1760px`.
- Render it from the repository root. `$browser` is `chromium` on Linux and
  `"/c/Program Files (x86)/Microsoft/Edge/Application/msedge.exe"` in Git Bash on Windows; `$root` is the checkout's
  absolute path (`pwd`, or `pwd -W` on Windows). The window is taller than the card because headless browsers can leave
  a blank band at the bottom, so the crop to 1600×900 is part of the render:

  ```sh
  dir="$root/artifacts/release-$version"
  "$browser" --headless=new --disable-gpu --hide-scrollbars --force-device-scale-factor=1 --allow-file-access-from-files \
    --user-data-dir="$dir/browser" --virtual-time-budget=3000 --window-size=1600,1100 --screenshot="$dir/card-full.png" "file:///${dir#/}/card.html"
  uv run --no-project --with pillow python -c "import sys; from PIL import Image; Image.open(sys.argv[1]).convert('RGB').crop((0, 0, 1600, 900)).save(sys.argv[2], optimize=True)" \
    "$dir/card-full.png" "$dir/wayfarer-$version-card.png"
  ```

- Read the PNG at full size and again scaled to 400 pixels wide. Done means the headline is clear and the subject
  of the screenshot recognisable at 400, no headline line touches the window, no `{{…}}` is left to replace (the comment
  at the top keeps its own), and nothing private shows. Then delete `card-full.png` and
  `browser/`, and send the user the PNG with the drafts, plus one line of alt text for it.
