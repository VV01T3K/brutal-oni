# ONI Asset Optimization Audit (RimPy / RimSort / `todds` Feasibility)

Evaluated against the frozen local installation of **Oxygen Not Included `U60-764025`** (`~/.local/share/Steam/steamapps/common/OxygenNotIncluded/OxygenNotIncluded_Data`) and live **ONI Moono `v2026.11.22.01`** Vulkan VRAM telemetry on `ice-city.sav`.

---

## 1. On-Disk Asset Inventory (`OxygenNotIncluded_Data/`, ~4.0 GiB total)

| Asset Container | Size | Contents |
|---|---:|---|
| `sharedassets0.assets.resS` | **1.8 GiB** | Pre-baked Unity texture/mesh binary streams |
| `StreamingAssets/*.bank` (53 files) | **929.9 MiB** | FMOD audio banks |
| `sharedassets0.assets` | **383 MiB** | Unity serialized asset metadata |
| `resources.assets.resS` | **286 MiB** | Pre-baked Unity texture streams |
| `StreamingAssets/*_bundle` (10 files) | **215.7 MiB** | DLC UnityFS bundles (`expansion1`, `dlc2..5`, `hires_*`, `cosmetic1`) |
| `resources.resource` | **162 MiB** | Pre-baked Unity audio/resource streams |
| `sharedassets2.assets` + `.resS` | **157 MiB** | Scene/UI assets |
| `StreamingAssets/*.po` / `.pot` | **24.9 MiB** | Localization strings |
| `StreamingAssets/*.yaml` (1,347 files) | **7.9 MiB** | Worldgen / element / POI YAML definitions |

---

## 2. Live Runtime Texture & VRAM Breakdown (Moono Vulkan 1.4, `ice-city.sav`)

Captured directly from `[engine] video memory` during `hotspots-icecity-6x`:

- **Total textures:** `3,789` (`3,471 MiB` requested VRAM)

| Texture Format | Count | VRAM | Share of Textures | `todds`/BC7 Candidate? |
|---|---:|---:|---:|---|
| **`DXT5` (BC3)** | **3,420** | **2,549 MiB** | **90.3%** | **No — already GPU block-compressed** |
| **`DXT1` (BC1)** | **134** | **135 MiB** | **3.5%** | **No — already GPU block-compressed** |
| **`RGBA32`** | 98 | 258 MiB | 2.6% | Partial only (UI/fonts/sprites; many non-4px-aligned or crisp UI) |
| **`RGBAFloat`** | 19 | 136 MiB | 0.5% | **NEVER** — simulation/property numerical data textures |
| **`Alpha8`** | 57 | 107 MiB | 1.5% | Low value (single-channel masks/glyphs; BC4 saves ~50 MiB max) |
| **`RGB24` → `RGBA8`** | 25 | 69 MiB | 0.7% | Minor (~50 MiB VRAM saving if BC1/BC7) |
| **Texture arrays (`DXT1`/`DXT5`)** | 3 | 96 MiB | 0.1% | **No — already GPU block-compressed** |

---

## 3. What Moono Already Caches / Optimizes

From `vendor/oni-moono/docs/ARCHITECTURE.md` and live logs:
1. **Background DLC bundle decompression & prefetching** (cut bundle load from ~9–11s to <0.6s).
2. **Persistent assembly conversion cache** (`oni-moono/conversions`, keyed by image hash).
3. **Persistent mod type-probe cache** (`oni-moono/mod-type-probes`).
4. **Anim-list trimming** (`trim-anim-lists`: freed `67.3 MiB` across `5,902` lists on startup).
5. **Async background texture uploads** and Vulkan pipeline caching.

---

## 4. Verdict: Why RimPy / RimSort / `todds` Does NOT Translate to Vanilla ONI

- **Why it works in RimWorld:** RimWorld Workshop mods ship thousands of loose uncompressed `.png` textures on disk, so `todds` batch-converting `.png → .dds` saves gigabytes of VRAM and minutes of startup.
- **Why it's low-ROI in ONI:**
  1. **93.8% of ONI's textures (`3,554 / 3,789`) are already BC1/BC3 (`DXT1`/`DXT5`) GPU-compressed** inside Unity `.resS`/`.bundle` containers.
  2. **Zero simulation TPS gain** — texture format has no effect on `SimEveryTick`, `StepTheSim`, or `BrainScheduler`.
  3. **Maximum theoretical VRAM savings** on the remaining non-data uncompressed textures (`RGBA32` + `RGB24` + `Alpha8`, excluding `RGBAFloat`) is **~200–300 MiB** out of 3.9 GiB (on a machine with 14.2 GiB VRAM budget), with high risk of degrading UI/font crispness or corrupting data textures.
  4. **Only scenario where a `todds`-style pass would help:** if a user runs **dozens of art-heavy Workshop mods** that ship loose uncompressed `.png` sprite sheets — and even then, only for startup time and VRAM, never simulation throughput.

**Classification:** `VERIFIED / REJECTED` for vanilla + DLC ONI Turbo (focus remains on simulation throughput and managed/native hot paths).
