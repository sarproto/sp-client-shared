# Cross-platform UI contract

All platform heads (Windows WPF, macOS Avalonia, Android, iOS) render the same portable
`TrustTunnel.Presentation` view models and must stay consistent in navigation, copy and palette.

## Single source of truth

`src/TrustTunnel.Presentation/UiContract.cs` defines:

- `UiContract.Sections` — canonical navigation keys/titles/icons/groups/subtitles. `MainViewModel`
  builds its `NavItems` only from this list.
- `UiContract.Texts` — shared user-facing strings (first-run title/hint, statuses, mode labels).
  `DashboardViewModel.HeroTitle` / `HeroHint` expose the first-run and normal states from here.
- `UiContract.MobileTabKeys` — tab order shown by mobile heads (mirrors desktop sections).
- `UiContract.Palette` — dark/light color tokens shared by every head.

## Rules for platform heads

1. Never hardcode a string that exists in `UiContract.Texts`; bind to the shared view model
   (`HeroTitle`, `HeroHint`, `FriendlyStatusTitle`, `FriendlyStatusHint`, `FriendlyModeTitle`, etc.)
   or reference `UiContract.Texts`.
2. Take navigation keys/titles from `MainViewModel.NavItems` / `UiContract.Sections`; mobile heads
   render every section in `MobileTabKeys` order.
3. Use `UiContract.Palette` tokens when adding or changing colors; keep platform theme resources in
   sync with these values.
4. Add new shared strings/palette entries to `UiContract` first, then update every head.

## Automated guarantees

- `tests/TrustTunnel.Shared.Tests/UiContractTests.cs` verifies that `MainViewModel` navigation and
  dashboard hero texts are derived from `UiContract`.
- `scripts/check-ui-contract.py` runs in every client repository CI (after checkout, before build)
  and fails if a platform head hardcodes a shared UI text or stops consuming the contract:

```bash
python3 shared/scripts/check-ui-contract.py --repo .
```
