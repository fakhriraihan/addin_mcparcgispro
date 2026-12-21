# ArcGIS Pro MCP Add-In v3.0 — Lightweight, Token-Efficient, Dual-Engine & Notebook Studio

Platform **Model Context Protocol (MCP) v3.0** untuk **ArcGIS Pro 3.x (.NET 10)** yang menghubungkan **VS Code**, **Claude (Desktop & Claude Code)**, dan **Antigravity** dengan konsumsi token super hemat (**~88–92% lebih irit token**), dukungan **Native Rust Binary (`mcp_bridge_rs`)**, **Headless Dual-Engine GIS (ArcPy + Open-Source Python GIS)**, pemanggilan data ala Antigravity dengan **`@` mentions & `/` slash commands**, serta **ArcGIS Notebook (`.ipynb`) & Python Script (`.py`/`.pyt`) Studio**.

---

## Apa yang Baru di v3.0?

### 1. Hemat Token ~90% & Super Ringan (Native Rust + Compact Router)
- **Compact Router Mode (`ARCGIS_MCP_PROFILE=compact`, aktif secara default)**:
  Alih-alih mengirim 42 skema tool panjang (~10.000 token setiap giliran chat), MCP hanya mengekspos **6 tool router ringkas** (`arcgis_hub`, `arcgis_catalog`, `arcgis_headless`, `arcgis_notebook`, `arcgis_layout`, `arcgis_slash`) + JSON output yang diminifikasi tanpa field `null`. Seluruh **42 tool C# ArcGIS Pro** tetap bisa diakses 100% lewat `arcgis_hub`! *(Jika ingin menampilkan 42 tool secara terpisah, cukup set `ARCGIS_MCP_PROFILE=full`.)*
- **Native Rust MCP Stdio Binary ([mcp_bridge_rs/](mcp_bridge_rs/))**:
  Hanya memakai `serde` + `serde_json` + raw loopback `TcpStream` (tanpa bloat async/TLS), menghasilkan binary `.exe` ~1 MB dengan RAM idle **< 2 MB** dan cold-start **< 1 ms**. Python hanya dipanggil *on-demand* saat komputasi spasial headless dijalankan.

### 2. Headless Dual-Engine GIS (ArcPy + Open-Source Fallback Tanpa Membeku di UI)
Tool `arcgis_headless` ([headless_engine.py](mcp_bridge/headless_engine.py)) menjalankan analisis spasial, 3D terrain, dan geostatistik **secara headless tanpa membebani UI ArcGIS Pro** (bahkan tetap jalan walaupun ArcGIS Pro sedang ditutup!):
- **`engine="auto"`**: Menggunakan `arcpy` jika tersedia dan ekstensi yang dibutuhkan berlisensi resmi (`arcpy.CheckExtension`), **atau otomatis beralih ke pustaka Open-Source Python GIS yang sah** (`geopandas`, `shapely`, `pyproj`, `numpy`, serta opsional `rasterio`/`scipy`) bila berjalan headless atau bila tier lisensi ArcGIS Pro (misalnya *Basic*) belum mencakup ekstensi opsional seperti *Spatial Analyst*, *3D Analyst*, atau *Geostatistical Analyst*!
- Operasi headless bawaan:
  - **Vector & Data Management**: `inspect`, `buffer` (otomatis konversi meter UTM pada layer lat/lon!), `clip`, `intersect`, `union`, `difference`, `dissolve`, `spatial_join`, `nearest_join`, `reproject`, `centroid`, `convex_hull`, `voronoi`, `simplify`, `query_filter` (+ statistik `min/max/sum/mean`), `calculate_field`.
  - **Geostatistics**: `idw` (Inverse Distance Weighting) & `kriging` (**Ordinary Kriging** eksponensial murni berbasis `numpy` + `geopandas`, menghasilkan grid `.asc`/`.tif`/`.gpkg` yang langsung bisa dibuka di ArcGIS Pro!).
  - **3D Surface & Terrain**: `terrain` (`slope`, `aspect`, `hillshade`) & `viewshed` (analisis visibilitas 3D radial pada DEM).
  - **Custom Headless Python**: `custom_python` + opsi `add_to_map: true` untuk langsung memasukkan hasil ke Map aktif ArcGIS Pro.

### 3. Pemanggilan Data Catalog Pane & Database dengan `@` dan `/` (Mirip Antigravity)
- **`@` Mentions Otomatis di Semua Tool** ([at_resolver.py](mcp_bridge/at_resolver.py) & [CatalogAndNotebookModule.cs](ArcGISProMcpAddIn/Bridge/Modules/CatalogAndNotebookModule.cs)):
  - `@gdb/Persil` atau `@gdb/Default.gdb/Jalan` → Feature Class / Tabel di dalam File Geodatabase (`.gdb`) atau Enterprise SDE (`.sde`) di Catalog Pane.
  - `@db/kota.gpkg/stasiun_hujan` → Layer di dalam database GeoPackage / SQLite (diindeks instan `<1 ms` via `sqlite3`!).
  - `@folder/Data/dem_jateng.tif` → File di dalam Folder Connection pada Catalog Pane ArcGIS Pro.
  - `@layer/Sungai` → Layer yang sedang aktif di Map/Scene.
  - `@notebook/analisis.ipynb` & `@script/proses.py` → ArcGIS Notebook & script Python.
  - `@nama_file` → Pencarian *fuzzy* otomatis di seluruh Catalog & folder proyek!
- **`/` Slash Commands** (tersedia baik sebagai native MCP Slash Prompts `/add`, `/catalog`, `/headless`, `/notebook`, `/layout` maupun via `arcgis_slash`):
  - `/catalog banjir` — Cari layer, database, folder, dan script.
  - `/add @gdb/Persil @db/kota.gpkg/jalan` — Tambahkan langsung dari Catalog/Database ke Map aktif.
  - `/inspect @db/kota.gpkg/jalan` — Cek skema field, CRS, jumlah fitur, & sampel atribut secara headless.
  - `/buffer @sungai.shp 100 @out/sungai_buf100m.gpkg` — Buffer metrik headless instan.
  - `/notebook new @notebook/analisis_banjir.ipynb` — Buat ArcGIS Notebook baru.

### 4. ArcGIS Notebook (`.ipynb`) & Python Script (`.py` / `.pyt`) Studio
Tool `arcgis_notebook` ([notebook_manager.py](mcp_bridge/notebook_manager.py)) memungkinkan AI menulis dan mengeksekusi kode langsung di dalam **ArcGIS Notebook** maupun script Python proyek Anda:
- `create` — Membuat file `.ipynb` berformat resmi kernel **`arcgispro-py3`** (`ArcGISPro`).
- `read`, `append_cell`, `insert_cell`, `edit_cell`, `delete_cell` — Menulis dokumentasi Markdown & sel kode ArcPy / GeoPandas.
- `run_cell` & `run_all` — Mengeksekusi sel (baik **`pro_live`** langsung di sesi `ArcGISPro.exe` dengan akses `arcpy.mp.ArcGISProject("CURRENT")`, **`propy_headless`**, maupun **`opensource`**) dan **menyimpan output `stdout` / hasil eksekusi langsung ke dalam JSON `.ipynb`**!
- `open_in_pro` — Mendaftarkan `.ipynb` ke Catalog Pane dan membukanya langsung di tab **ArcGIS Notebook** di dalam ArcGIS Pro (`Geoprocessing.OpenNotebook`).
- `write_script`, `patch_script`, `run_script` — Membuat, mengedit sebagian (*patch*), dan menjalankan script `.py` atau Python Toolbox `.pyt`.

---

## Step Instalasi

### 1. Build & Install Add-In ArcGIS Pro (.NET 10)
```powershell
.\scripts\build_addin.ps1 -Install
```
*(Tambahkan `-ArcGISProPath "D:\Program Files\ArcGIS\Pro"` bila ArcGIS Pro berada di lokasi custom.)*

### 2. (Opsional) Compile Native Rust Binary agar Ekstra Ringan
Jika Rust (`cargo`) sudah terpasang (`winget install Rustlang.Rustup`):
```powershell
.\scripts\build_rust_bridge.ps1
```
*(Jika belum menginstal Rust, Anda **tidak perlu khawatir** — `configure_clients.py` otomatis memakai `mcp_bridge/server.py` yang sudah 100% bebas dependensi dan mendukung semua fitur v3.0, lalu otomatis beralih ke `arcgis-pro-mcp.exe` begitu binary Rust tersedia!)*

### 3. Daftarkan ke VS Code, Claude, dan Antigravity
```powershell
python .\scripts\configure_clients.py --clients vscode claude antigravity --profile compact
```
*(Opsional: tambahkan `--data-dirs "D:\DATA_GIS;D:\PROYEK"` agar semua folder data GIS Anda langsung terindeks oleh `@` mentions.)*

---

## Contoh Prompt Gaya Antigravity (`@` & `/`)

- **Menambah Data dari Catalog & Database**:
  > `"/add @gdb/Batas_Kecamatan @db/hidrologi.gpkg/stasiun_hujan @folder/DEM/lereng.tif"`
- **Analisis Headless (Otomatis Fallback Open-Source bila Lisensi Ekstensi Tidak Tersedia)**:
  > *"Interpolasi curah hujan dari `@db/hidrologi.gpkg/stasiun_hujan` pada field `curah_hujan` menggunakan Ordinary Kriging secara headless ke `@out/hujan_kriging.asc`, hitung slope-nya, lalu masukkan hasilnya ke peta aktif."*
- **Menulis & Menjalankan ArcGIS Notebook Sendiri**:
  > *"Buat ArcGIS Notebook `@notebook/analisis_risiko.ipynb`, tulis penjelasan Markdown dan sel Python untuk menghitung buffer sungai 150m serta statistik luas terdampak per kecamatan, jalankan semua selnya sampai output tersimpan di notebook, lalu buka notebook tersebut di ArcGIS Pro."*
- **1-Call Quick Layout Hemat Token**:
  > *"Gunakan `/layout` untuk membuat `Peta_Curah_Hujan` ukuran A3 Landscape dalam 1 batch call, cek preview screenshot-nya, dan export ke `D:\Output\Peta_Curah_Hujan.pdf`."*

---

## Verifikasi & Unit Tests

```powershell
python -m unittest discover -s tests -v
```
