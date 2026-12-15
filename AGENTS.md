# Duxel.Game repository guide

## GitHub releases

- Create a GitHub release only when the minor number `y` in `x.y.z` increases. Record each patch in the version history in [README.md](README.md#version-history) and [README.ko.md](README.ko.md#버전별-변경-사항). Include all changes since the last GitHub release in the next one, grouped by version.
- Write the title, instructions and history in English. End with a short `## 한국어 요약` section. Use Korean only in that section.
- Verify the tag commit, downloads and checksums before publishing. Keep NuGet publication and GitHub release approval separate.
