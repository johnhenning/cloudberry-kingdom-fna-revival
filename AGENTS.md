# Repository guidance

- Keep this repository limited to tooling, documentation, patches, and original
  extension code. Apply patches and build the game in a separate local checkout
  of Pwnee Studios' source.
- Preserve Revival's `LICENSE` and `NOTICE.md`. Credit Pwnee Studios for the
  original game and FNA Revival for its tooling and patches.
- Keep desktop preview changes separate from the R36S patching workflow.
- Run `python -B -m unittest discover -s tests/lobbies -v` for lobby changes.
  Check patch application and compilation in a separate local checkout for
  game integration changes.
