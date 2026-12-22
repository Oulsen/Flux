#!/bin/bash
# The notes of a GitHub release, from CHANGELOG.md. .github/workflows/release.yml puts them on
# the draft; by hand, to look at them first:
#
#   tools/release-notes.sh <tag> [issue list: lines "<number><TAB><title>"] > notes.md
#
#   - a line to replace before publishing: the release in one sentence, and anything somebody
#     has to do after updating
#   - highlights drafted from the features and fixes, to be edited for the people who use Flux
#   - the tag's "## vX.Y.Z" section under "New" and "Fixed", without the title prefixes, each
#     with its issue number when the issue list has that exact title
#   - how to install or update
#
# Stops when the tag is no version, <Version> is another one, or the section is missing,
# empty or holds anything but (FEATURE) and (BUG) bullets. A bullet without an issue is
# allowed, and named on stderr: a retyped title loses its number that way. A test tag
# vX.Y.Z-testN reads the section of vX.Y.Z.
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
tag=${1:?usage: release-notes.sh <tag> [issue list]}
issues=${2:-/dev/null}
slug=${GITHUB_REPOSITORY:-Oulsen/Flux}

die() { echo "release-notes: $*" >&2; exit 1; }

[[ $tag =~ ^v([0-9]+\.[0-9]+\.[0-9]+)(-test[0-9]+)?$ ]] || die "'$tag' is no version tag (vX.Y.Z, or vX.Y.Z-testN for a try)"
version=${BASH_REMATCH[1]}
props=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")
[ "$props" = "$version" ] || die "<Version> is $props, the tag is $tag"
[ -r "$issues" ] || die "cannot read the issue list $issues"

# The path goes through the environment: awk reads backslashes in a -v value as escapes, and on
# Windows the path has them.
tr -d '\r' < "$root/CHANGELOG.md" | ISSUES="$issues" awk -v version="v$version" '
  BEGIN {
    issues = ENVIRON["ISSUES"]
    while ((getline line < issues) > 0) {
      sub(/\r$/, "", line)
      tab = index(line, "\t")
      if (tab) number[substr(line, tab + 1)] = substr(line, 1, tab - 1)
    }
  }

  /^## / { on = ($0 == "## " version); if (on) seen = 1; next }
  !on || /^[ \t]*$/ { next }

  {
    if (index($0, "- (FEATURE) ") == 1) kind = 1
    else if (index($0, "- (BUG) ") == 1) kind = 2
    else { print "release-notes: no (FEATURE) or (BUG) bullet in " version ": " $0 > "/dev/stderr"; bad = 1; next }

    full = substr($0, 3)
    title = substr(full, index(full, ") ") + 2)
    if (issues != "/dev/null" && !(full in number)) print "release-notes: no issue with this exact title: " full > "/dev/stderr"
    item[kind] = item[kind] "- " title ((full in number) ? " (#" number[full] ")" : "") "\n"

    # A fix is titled by what went wrong, so it is marked as fixed among the highlights.
    highlights[kind] = highlights[kind] "- " (kind == 2 ? "Fixed: " tolower(substr(title, 1, 1)) substr(title, 2) : title) "\n"
  }

  END {
    if (bad) exit 1
    if (!seen) { print "release-notes: CHANGELOG.md has no ## " version " section" > "/dev/stderr"; exit 1 }
    if (item[1] item[2] == "") { print "release-notes: the ## " version " section of CHANGELOG.md is empty" > "/dev/stderr"; exit 1 }
    print "**Before publishing, replace this line** with the release in one sentence, and with anything somebody has to do after updating. Then edit the highlights below for the people who use Flux."
    printf "\n%s%s", highlights[1], highlights[2]
    if (item[1] != "") printf "\n### New\n%s", item[1]
    if (item[2] != "") printf "\n### Fixed\n%s", item[2]
  }'

cat <<NOTES

### Install or update
An installed Flux offers this update itself. For a new install, download \`Flux-win-Setup.exe\` below and run it. It isn't code-signed, so SmartScreen warns the first time: choose "More info", then "Run anyway". The [README](https://github.com/$slug/blob/$tag/README.md) has the requirements and the first steps.
NOTES
