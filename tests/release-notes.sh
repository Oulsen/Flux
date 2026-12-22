#!/bin/bash
# tools/release-notes.sh against made-up changelogs, and against the real one. Offline, in a
# temporary folder; CI runs it.
set -u
root=$(cd "$(dirname "$0")/.." && pwd)
temp=$(mktemp -d)
trap 'rm -rf "$temp"' EXIT
mkdir -p "$temp/tools"
cp "$root/tools/release-notes.sh" "$temp/tools/"
script=$temp/tools/release-notes.sh
failed=0

check() { # check <description> <command...>
  if "${@:2}"; then echo "ok    $1"; else echo "WRONG $1"; failed=1; fi
}
has() { grep -qxF -- "$1" <<< "$notes"; }
hasnot() { ! grep -qF -- "$1" <<< "$notes"; }
version() { printf '<Project>\r\n    <Version>%s</Version>\r\n</Project>\r\n' "$1" > "$temp/Directory.Build.props"; }
stops() { # stops <description> <text on stderr> <tag> [issue list]
  if bash "$script" "${@:3}" > /dev/null 2> "$temp/err"; then echo "WRONG $1: exit 0"; failed=1
  else check "$1" grep -qF -- "$2" "$temp/err"; fi
}

version 1.3.0
printf '%s\r\n' '# Changelog' '' 'Some words.' '' '## v1.3.0' '' '- (BUG) The page goes "blank"' '- (FEATURE) A new thing' '- (FEATURE) Another' \
  '' '## v1.2.0' '' '- (BUG) An old one' > "$temp/CHANGELOG.md"
printf '14\t(BUG) The page goes "blank"\r\n9\t(FEATURE) A new thing\n' > "$temp/issues.txt"

notes=$(bash "$script" v1.3.0 "$temp/issues.txt" 2> "$temp/err")
check 'starts with the line to replace' grep -q '^\*\*Before publishing, replace this line' <<< "$(head -n 1 <<< "$notes")"
check 'the headings in order' [ "$(grep '^### ' <<< "$notes" | tr '\n' '|')" = '### New|### Fixed|### Install or update|' ]
check 'the prefix off and the number on' has '- A new thing (#9)'
check 'a title with quotes keeps its number' has '- The page goes "blank" (#14)'
check 'a bullet without an issue stays, without a number' has '- Another'
check '... and is named' grep -qF 'no issue with this exact title: (FEATURE) Another' "$temp/err"
check 'a fix reads as one among the highlights' has '- Fixed: the page goes "blank"'
check 'only the section of the tag' hasnot 'An old one'
check 'no carriage returns' hasnot $'\r'

# The release runs on Windows, where the runner names its temporary folder with backslashes.
if command -v cygpath > /dev/null; then
  notes=$(bash "$script" v1.3.0 "$(cygpath -w "$temp/issues.txt")" 2> /dev/null)
  check 'a Windows path to the issue list' has '- A new thing (#9)'
fi

notes=$(GITHUB_REPOSITORY=someone/fork bash "$script" v1.3.0-test2 2> "$temp/err")
check 'a test tag reads the section of its version' has '- A new thing'
check '... and links at the test tag' grep -qF 'someone/fork/blob/v1.3.0-test2/README.md' <<< "$notes"
check 'no issue list, no warnings' [ ! -s "$temp/err" ]

stops 'an issue list that is not there' 'cannot read the issue list' v1.3.0 "$temp/nowhere.txt"
stops 'no version tag' 'is no version tag' v1.3
stops 'another version in the build' '<Version> is 1.3.0, the tag is v1.4.0' v1.4.0
version 1.4.0
stops 'no section for the version' 'no ## v1.4.0 section' v1.4.0
printf '%s\n' '## v1.4.0' '' '## v1.3.0' '- (BUG) x' > "$temp/CHANGELOG.md"
stops 'an empty section' 'is empty' v1.4.0
printf '%s\n' '## v1.4.0' '- (DEV) Our own tool' '- (BUG) x' > "$temp/CHANGELOG.md"
stops 'a bullet of another kind' 'no (FEATURE) or (BUG) bullet' v1.4.0

# The version in the build always has notes: whoever raises it writes its section.
current=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$root/Directory.Build.props")
check "the changelog has notes for $current" bash -c '"$0" "$1" > /dev/null' "$root/tools/release-notes.sh" "v$current"

[ "$failed" = 0 ] && echo 'ALL OK' || { echo FAILED; exit 1; }
