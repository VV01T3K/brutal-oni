# U60 + Moono Compatibility Audit of Your 68 Workshop Mods

Checked all 68 installed Workshop IDs on 2026-12-18 against [Moono v2026.12.17.02's compatibility table](https://github.com/tigin-backwards/oni-moono/blob/v2026.12.17.02/docs/MOD_COMPATIBILITY.md). Mod Profile Manager now passes. These are upstream U60 results across several builds. The isolated 766861 benchmarks load only the three BrutalOni mods.

- **Total subscribed:** 68
- **✅ Clean on U60 + Moono:** 55
- **⚠️ Minor warning:** 6
- **❌ Broken on U60 / upstream:** 6
- **⬜ Not in Moono's table:** 1

## ❌ Broken on U60 / Upstream (Disable These First)

| Mod | ID | Original | Moono | Parity | Notes |
| --- | --- | --- | --- | --- | --- |
| Analyzer Doors | [2841162578](https://steamcommunity.com/sharedfiles/filedetails/?id=2841162578) | ❌ | ❌ | ⬜ | fails to load in the original as well, in the colony, in its sweep batch: the crash screen opens while the save loads; PeterHan.PLib.Detours.DetourException: Unable to find sideScreenConfigContentBody on type DetailsScre |
| Better Farming Effects and Tweaks | [2778941969](https://steamcommunity.com/sharedfiles/filedetails/?id=2778941969) | ❌ | ❌ | ⬜ | broken on U60 (builds 761015 to 764025): it reads `Database.PlantAttributes.YieldAmount`, which U60 renamed `YieldFactor`; on build 763023 its patch on `SpaceTreeConfig.CreatePrefab` throws a MissingFieldException in `Assets.OnPrefabInit` and the original exits while loading; not run in ours |
| Better Info Cards | [1960947963](https://steamcommunity.com/sharedfiles/filedetails/?id=1960947963) | ❌ | ❌ | ⬜ | broken on U60 (seen on builds 761211 and 763023): its patch on `SelectToolHoverTextCard.UpdateHoverElements` fails (HarmonyException) and the original exits at start; not run in ours |
| Bio-Inks: Rechargeable Printing Pods | [2869608898](https://steamcommunity.com/sharedfiles/filedetails/?id=2869608898) | ❌ | ❌ | ⬜ | broken upstream: its printing pod side screen calls `Dropdown.OptionData(string, Sprite)`, which the game's UI library no longer has, so the selected pod (with the mod's BioPrinter) shows no Bio-Ink screen and the crash report screen opens (spec tests/e2e/mods/2869608898-bio-inks.yaml) (same in the original) |
| Lightning fast Menus | [1852077143](https://steamcommunity.com/sharedfiles/filedetails/?id=1852077143) | ❌ | ❌ | ⬜ | broken upstream: ships no mod_info.yaml, which KMod requires since 2021: it logs "Is missing a mod_info.yaml file and will not be loaded" and leaves the mod disabled (spec tests/e2e/mods/flagged-no-mod-info.yaml) (same in the original) |
| More Plants | [2819853217](https://steamcommunity.com/sharedfiles/filedetails/?id=2819853217) | ❌ | ❌ | ⬜ | fails to load in the original as well, in its sweep batch |

## ⚠️ Minor Warnings

| Mod | ID | Original | Moono | Parity | Notes |
| --- | --- | --- | --- | --- | --- |
| Automatic Geyser Calculation | [2631833478](https://steamcommunity.com/sharedfiles/filedetails/?id=2631833478) | ✅ | ✅ | ⚠️ | spec tests/e2e/mods/2631833478-automatic-geyser-calculation.yaml: a steam vent placed in the base and selected shows the Flow Information section (average active flow, eruption buffer, totals "(Requires Analysis)") as in the original, but its heat lines differ: the game formats them with StringBuilder.Append(float), "Erupting: 498.1159 kDTU/s" in the original and "498.11588 kDTU/s" in ours (ARCHITECTURE D2, shortest round-trip on .NET), so two labels are 7 px wider; known findings: `float-tostring-shortest` |
| Bionics Access Control | [3438001141](https://steamcommunity.com/sharedfiles/filedetails/?id=3438001141) | ✅ | ✅ | ⚠️ | spec tests/e2e/mods/3438001141-bionics-access-control.yaml: a Pneumatic Door built and selected carries the mod's component; its access screen as in the original; known findings: `scroll-normalized-position` |
| Blueprints Expanded | [3468585385](https://steamcommunity.com/sharedfiles/filedetails/?id=3468585385) | ✅ | ✅ | ⚠️ | spec tests/e2e/mods/3468585385-blueprints-expanded.yaml: a blueprint created, chosen, rotated and placed through its windows ([#6](https://github.com/tigin-backwards/oni-moono/issues/6) fixed), screens within 0.6 % of the original's pixels; the preview's scroll view reports normalizedPosition x 1 (0 in the original) and its content sits up to 30 px aside (no more than 0.4 % of the window's pixels differ) |
| Pip Plant Overlay | [2493100777](https://steamcommunity.com/sharedfiles/filedetails/?id=2493100777) | ✅ | ✅ | ⚠️ | spec tests/e2e/mods/2493100777-pip-plant-overlay.yaml: the Pip Planting overlay from its overlay-bar button: mode, legend and world view match (shots within 1 %); fails on the legend's scrollbar, value 1 in ours, 0 in the original (content fits; the Scrollbar side of scroll-normalized-position); known findings: `scroll-normalized-position` |
| Smart Pumps | [1887986467](https://steamcommunity.com/sharedfiles/filedetails/?id=1887986467) | ✅ | ✅ | ⚠️ | spec tests/e2e/mods/1887986467-smart-pumps.yaml: a Filtered Gas Pump built from copper and a plastic gasket gets the element filter side screen; Oxygen chosen there becomes what the pump takes in; the side screen's layout and pixels match; known findings: `unused-input-caret-layout` |
| Sweep By Type | [1863428350](https://steamcommunity.com/sharedfiles/filedetails/?id=1863428350) | ✅ | ✅ | ⚠️ | spec tests/e2e/mods/1863428350-sweep-by-type.yaml: the filtered sweep marks only the checked material, and its list looks as in the original (no pixel differs); its layout dump does not match: a nested canvas reports scaleFactor 1 (0.86 in the original), its scroll view normalizedPosition x 1 (0), and an unused input field has laid out its caret |

## ⬜ Not Listed in Moono's Compatibility Table

| Mod | ID | Static ID |
| --- | --- | --- |
| Fluid Shipping | [1794548334](https://steamcommunity.com/sharedfiles/filedetails/?id=1794548334) | `1794548334.Steam` |

## ✅ Clean on U60 + Moono

| Mod | ID | Original | Moono | Parity |
| --- | --- | --- | --- | --- |
| [Vanilla + DLC] Biobot Upgrades | [3089113205](https://steamcommunity.com/sharedfiles/filedetails/?id=3089113205) | ✅ | ✅ | ✅ |
| [Vanilla + DLC] Configurable Build Menus | [2669076399](https://steamcommunity.com/sharedfiles/filedetails/?id=2669076399) | ✅ | ✅ | ✅ |
| Achievement Enabler | [1830166724](https://steamcommunity.com/sharedfiles/filedetails/?id=1830166724) | ✅ | ✅ | ✅ |
| Airlock Door | [2094698134](https://steamcommunity.com/sharedfiles/filedetails/?id=2094698134) | ✅ | ✅ | ✅ |
| Batteries Charge Sensor | [2449847174](https://steamcommunity.com/sharedfiles/filedetails/?id=2449847174) | ✅ | ✅ | ✅ |
| Better Multitool Animations | [2219686881](https://steamcommunity.com/sharedfiles/filedetails/?id=2219686881) | ✅ | ✅ | ✅ |
| Bigger Camera Zoom Out | [1717463209](https://steamcommunity.com/sharedfiles/filedetails/?id=1717463209) | ✅ | ✅ | ✅ |
| Buildable Dirt Tile | [1837883076](https://steamcommunity.com/sharedfiles/filedetails/?id=1837883076) | ✅ | ✅ | ✅ |
| ChainedDeconstruction | [1737893485](https://steamcommunity.com/sharedfiles/filedetails/?id=1737893485) | ✅ | ✅ | ✅ |
| Colorful Shinebugs | [1702980293](https://steamcommunity.com/sharedfiles/filedetails/?id=1702980293) | ✅ | ✅ | ✅ |
| Custom Reservoirs | [2407398520](https://steamcommunity.com/sharedfiles/filedetails/?id=2407398520) | ✅ | ✅ | ✅ |
| Customizable Speed | [2002421412](https://steamcommunity.com/sharedfiles/filedetails/?id=2002421412) | ✅ | ✅ | ✅ |
| Deodorizers Drop Canisters | [2972215569](https://steamcommunity.com/sharedfiles/filedetails/?id=2972215569) | ✅ | ✅ | ✅ |
| Dumping Sign | [2794010196](https://steamcommunity.com/sharedfiles/filedetails/?id=2794010196) | ✅ | ✅ | ✅ |
| Duplicant Status Bar | [3682732647](https://steamcommunity.com/sharedfiles/filedetails/?id=3682732647) | ✅ | ✅ | ✅ |
| Element Capture Capsule | [2781902332](https://steamcommunity.com/sharedfiles/filedetails/?id=2781902332) | ✅ | ✅ | ✅ |
| Falling Sand | [1855163252](https://steamcommunity.com/sharedfiles/filedetails/?id=1855163252) | ✅ | ✅ | ✅ |
| Fast Save | [1867707267](https://steamcommunity.com/sharedfiles/filedetails/?id=1867707267) | ✅ | ✅ | ✅ |
| Insulated Joint Plate [FIXED] | [3434920353](https://steamcommunity.com/sharedfiles/filedetails/?id=3434920353) | ✅ | ✅ | ✅ |
| Lumos Maxima | [1793933820](https://steamcommunity.com/sharedfiles/filedetails/?id=1793933820) | ✅ | ✅ | ✅ |
| Mod Profile Manager [MPM] | [2854869130](https://steamcommunity.com/sharedfiles/filedetails/?id=2854869130) | ✅ | ✅ | ✅ |
| Mod Updater | [2018291283](https://steamcommunity.com/sharedfiles/filedetails/?id=2018291283) | ✅ | ✅ | ✅ |
| More Marble Sculptures | [2789182100](https://steamcommunity.com/sharedfiles/filedetails/?id=2789182100) | ✅ | ✅ | ✅ |
| More Small Sculptures | [2875363453](https://steamcommunity.com/sharedfiles/filedetails/?id=2875363453) | ✅ | ✅ | ✅ |
| No Drop // by @Ony 👾 | [1868454866](https://steamcommunity.com/sharedfiles/filedetails/?id=1868454866) | ✅ | ✅ | ✅ |
| No Long Commutes | [1725950119](https://steamcommunity.com/sharedfiles/filedetails/?id=1725950119) | ✅ | ✅ | ✅ |
| No Manual Delivery | [2047308624](https://steamcommunity.com/sharedfiles/filedetails/?id=2047308624) | ✅ | ✅ | ✅ |
| No Sensor Limits | [2277619848](https://steamcommunity.com/sharedfiles/filedetails/?id=2277619848) | ✅ | ✅ | ✅ |
| Nuclear Processing | [2614715953](https://steamcommunity.com/sharedfiles/filedetails/?id=2614715953) | ✅ | ✅ | ✅ |
| Overjoy Chance Rebalanced | [3207798260](https://steamcommunity.com/sharedfiles/filedetails/?id=3207798260) | ✅ | ✅ | ✅ |
| Plan Buildings Without Materials | [1717526174](https://steamcommunity.com/sharedfiles/filedetails/?id=1717526174) | ✅ | ✅ | ✅ |
| Queue For Sinks | [1881925531](https://steamcommunity.com/sharedfiles/filedetails/?id=1881925531) | ✅ | ✅ | ✅ |
| Raincheck (Printing Pod Time Refund) | [1872801058](https://steamcommunity.com/sharedfiles/filedetails/?id=1872801058) | ✅ | ✅ | ✅ |
| Research Queue | [1893887916](https://steamcommunity.com/sharedfiles/filedetails/?id=1893887916) | ✅ | ✅ | ✅ |
| Resource Sensor | [2911545239](https://steamcommunity.com/sharedfiles/filedetails/?id=2911545239) | ✅ | ✅ | ✅ |
| Rover's Recharger | [2761462871](https://steamcommunity.com/sharedfiles/filedetails/?id=2761462871) | ✅ | ✅ | ✅ |
| Scaffolds | [3103376569](https://steamcommunity.com/sharedfiles/filedetails/?id=3103376569) | ✅ | ✅ | ✅ |
| Schedule Master // by @Ony 👾 | [1865119054](https://steamcommunity.com/sharedfiles/filedetails/?id=1865119054) | ✅ | ✅ | ✅ |
| Sealed Pitcher Pump | [2732419691](https://steamcommunity.com/sharedfiles/filedetails/?id=2732419691) | ✅ | ✅ | ✅ |
| Shinebug Reactor | [2699868121](https://steamcommunity.com/sharedfiles/filedetails/?id=2699868121) | ✅ | ✅ | ✅ |
| Show Building Ranges | [1960996649](https://steamcommunity.com/sharedfiles/filedetails/?id=1960996649) | ✅ | ✅ | ✅ |
| Simpler Pip Plant Rule (Vanilla/DLC) | [1859560108](https://steamcommunity.com/sharedfiles/filedetails/?id=1859560108) | ✅ | ✅ | ✅ |
| Stock Bug Fix | [1967921388](https://steamcommunity.com/sharedfiles/filedetails/?id=1967921388) | ✅ | ✅ | ✅ |
| Suit Docks Stores 75kg Oxygen | [1706161210](https://steamcommunity.com/sharedfiles/filedetails/?id=1706161210) | ✅ | ✅ | ✅ |
| Suppress Notifications | [1832319118](https://steamcommunity.com/sharedfiles/filedetails/?id=1832319118) | ✅ | ✅ | ✅ |
| Sweepy Tweaks | [2837727153](https://steamcommunity.com/sharedfiles/filedetails/?id=2837727153) | ✅ | ✅ | ✅ |
| Thermal Tooltips | [1983504552](https://steamcommunity.com/sharedfiles/filedetails/?id=1983504552) | ✅ | ✅ | ✅ |
| Thermo Sensor Tile | [1974008313](https://steamcommunity.com/sharedfiles/filedetails/?id=1974008313) | ✅ | ✅ | ✅ |
| Todo List | [3503958913](https://steamcommunity.com/sharedfiles/filedetails/?id=3503958913) | ✅ | ✅ | ✅ |
| Traffic Overlay | [2208398090](https://steamcommunity.com/sharedfiles/filedetails/?id=2208398090) | ✅ | ✅ | ✅ |
| Transit Tubes Expanded | [3430960564](https://steamcommunity.com/sharedfiles/filedetails/?id=3430960564) | ✅ | ✅ | ✅ |
| True Spices | [3303976854](https://steamcommunity.com/sharedfiles/filedetails/?id=3303976854) | ✅ | ✅ | ✅ |
| Visual Fixes and Tweaks | [3455710156](https://steamcommunity.com/sharedfiles/filedetails/?id=3455710156) | ✅ | ✅ | ✅ |
| Waste Not, Want Not | [2567122431](https://steamcommunity.com/sharedfiles/filedetails/?id=2567122431) | ✅ | ✅ | ✅ |
| 自然种植盒（Natural Plant Box） | [3243440327](https://steamcommunity.com/sharedfiles/filedetails/?id=3243440327) | ✅ | ✅ | ✅ |
