# TOR Tools: repository map

A quick guide to what lives where in this repository and how the pieces fit together.
It is written for modders and for Claude, so nobody has to work it out again.

## 1. What this is

TOR Tools (code name "TORTools") is a tool for editing the XML data files of
**The Old Realms**, a mod for Mount & Blade II: Bannerlord. It is written in C# on
.NET 10, with Avalonia 12 for the windows and buttons. Windows is the main platform;
Linux also works.

It has three parts:

| Part | What it is | Folder |
|---|---|---|
| **Desktop editor** | A program with windows: open a mod file, edit it as a table, save. | [`src/TORTools.App/`](src/TORTools.App/) |
| **MCP server** | A background program that lets Claude read and edit the same files. No window. | [`src/TORTools.Mcp.Host/`](src/TORTools.Mcp.Host/) |
| **Shared engine** | The code both programs use: reading/saving XML, schemas, checks. No windows. | [`src/TORTools.Core/`](src/TORTools.Core/) |

The mod's own files are **not** in this repository. They live in the mod's repos
(`TOR_Core`, `TOR_Armory`, `TOR_Environment`), normally in Bannerlord's `Modules` folder.
See [Workspace: finding the mod files](#33-workspace-finding-the-mod-files).

## 2. Folder and file map

`bin/` and `obj/` folders (build output) are left out.

```
TOR_Tools/
├── src/
│   ├── TORTools.Core/          Shared engine (no UI), used by both programs
│   ├── TORTools.App/           Desktop editor (Avalonia)
│   └── TORTools.Mcp.Host/      MCP server for Claude
├── tests/
│   └── TORTools.Core.Tests/    Automated tests for the shared engine (xUnit)
├── schemas/                    28 JSON "rulebooks", one per mod XML file
├── data/                       Data files owned by this tool (see 2.4)
├── templates/                  Template for translation language folders
├── docs/                       PDF guides and string-category reference
├── scripts/                    Release build script + old one-off helpers
├── .githooks/                  Git hooks: release rebuild + Git LFS
├── .claude/CLAUDE.md           Instructions for Claude (partly outdated)
├── release/                    Pre-built Windows desktop editor   (Git LFS)
├── release-mcp/                Pre-built Windows MCP server       (Git LFS)
├── release-linux/              Pre-built Linux desktop editor     (Git LFS)
├── release-linux-mcp/          Pre-built Linux MCP server         (Git LFS)
├── TOR_Tools.bat               Windows shortcut: starts release/TORTools.App.exe
├── TOR_Tools.sh                Linux shortcut: starts release-linux/TORTools.App
├── build-release.bat           OLD Windows-only builder. Do not use (see 5)
├── Directory.Build.props       Build settings for every project (see 5.4)
├── TORTools.slnx               Solution file (App, Core, Tests; not the MCP server)
├── .gitattributes              Git LFS rules + line-ending rules
├── .gitignore
└── LICENSE
```

### 2.1 `src/TORTools.Core/` (shared engine)

| Folder | What is in it |
|---|---|
| `Configuration/` | `StartupOptions`: reads command-line options and environment variables (used by the MCP server). |
| `Workspace/` | `WorkspaceService`: loads the saved workspace config, auto-detects mod folders, lists the XML files. `WorkspaceResolver`: picks each path from several sources in priority order. |
| `Schema/` | `SchemaService` loads the files in `schemas/`. `SchemaDefinition` and `ColumnDisplayInfo` describe them in code. |
| `Validation/` | Checks entries against the schema rules and reports problems. |
| `Models/` | In-memory shapes of the data: `XmlEntry`, `XmlDocumentWrapper`, `WorkspaceConfig`, and `Translation/`. |
| `Services/` | The working parts (see below). |
| `Commands/` | Undoable edits: edit a cell, add/delete/duplicate a row or variation. |
| `DocumentStore/` | `IDocumentStore` + `StandaloneDocumentStore`: keeps files in memory and saves after every change. **Used only by the MCP server.** |
| `SpritePack/` | Bannerlord texture work: `Tpac/` (read/write `.tpac` texture packs), `Rdc/` (runtime data cache), `Atlas/` (pack sprites into sheets), `TpacExtractor`, `SpriteDataCatalog`. |

Key services in `Services/`:

| Service | Job |
|---|---|
| `XmlDocumentService` | Reads and saves XML **without** changing layout, so a diff shows only real value changes. |
| `CrossReferenceService` | Links between files (e.g. a troop's item IDs). Supplies valid IDs for autocomplete and finds broken links. |
| `GitValueService` | Runs `git show HEAD:<path>` to get the last committed values, so the editor can show what changed. |
| `UndoRedoService` | Undo/redo history for the desktop editor. |
| `ItemCatalogService`, `FactionCatalogService`, `AbilityCatalogService`, `CraftingPieceCatalogService`, `ItemTraitCatalogService` | Load lists of items, factions, abilities, etc. for pickers and checks. |
| `IconService` | Loads item icons from `TOR_Armory/GUI`. |
| `FbxLoaderService` | Loads 3D models (FBX) for the 3D preview. |
| `LocalizationHelper` | Handles `{=str_id}Text` localization keys. |
| `StringCategoryService` | Guesses a category for a string from its ID. |
| `TupleListService` | Edits fields that hold lists of value pairs. |
| `FilePathResolver` | Finds the tool's `data/` folder and other files relative to the running program. |
| `Translation/` | Translation sheets, `LanguageDataGenerator`, and a translation cache. |

### 2.2 `src/TORTools.App/` (desktop editor)

| Item | What is in it |
|---|---|
| `Program.cs`, `App.axaml(.cs)` | Start-up. `App.axaml.cs` also watches for a `shutdown.signal` file (see gotcha 11). |
| `Views/` | Windows and panels: `MainWindow`, `FileTabView` (the main table editor), `EquipmentFileTabView`, `WeaponPartsEditorView`, `TranslationSheetView`, `TpacViewerWindow`, `TagEditorPopup`, `TupleEditorPopup`, and `Dialogs/`. |
| `ViewModels/` | The logic behind each view (MVVM pattern: views show data, view models hold it). |
| `Services/` | `FileLoaderService`, `FileSaverService`, `FileEditManager`, `ValidationCoordinator`, `BannerImageService`. |
| `Controls/` | `OpenGLViewport` for the 3D preview. |
| `Helpers/`, `Converters/`, `Commands/`, `Themes/`, `Models/` | Small support code and cell styles. |

Most editor behaviour lives in two big files:
[`Views/FileTabView.axaml.cs`](src/TORTools.App/Views/FileTabView.axaml.cs) (about 4,600 lines) and
[`ViewModels/FileTabViewModel.cs`](src/TORTools.App/ViewModels/FileTabViewModel.cs) (about 2,100 lines).
Start there when changing how editing works.

### 2.3 `src/TORTools.Mcp.Host/` (MCP server)

| Item | What is in it |
|---|---|
| [`Program.cs`](src/TORTools.Mcp.Host/Program.cs) | Start-up: protects stdout, reads options, resolves the workspace, prints a report, registers the tools. |
| `Tools/` | One file per tool group (files, entries, queries, strings, translations, settlements, textures, sprites, scenes). |
| `Services/QueryService.cs` | Filtering and sorting used by the query tools. |

### 2.4 Other folders

| Folder | What it holds |
|---|---|
| [`schemas/`](schemas/) | One JSON file per mod XML file (e.g. `tor_troops.json`). Each lists the fields: display name, type, allowed values (`enumValues` with `value`/`displayName`), `required`, column `order` and `width`, `group`, links to other files (`crossReference`), and so on. **Project rule: schemas are the source of truth. Never hardcode schema knowledge in C#.** |
| [`data/`](data/) | Files owned by this tool, not by the mod. `tor_attributes.xml`, `tor_races.xml` and `tor_tags.xml` appear in the editor's file list; a file here wins over a same-named file in a mod repo. `tor_strings_metadata.xml` and `tor_string_overrides_metadata.xml` store extra info (category, subcategory) for strings, kept out of the mod's own files. `culture_colors.json` gives faction colours. |
| [`templates/`](templates/) | `language_data_template.xml`: the list of files each translation language should have. |
| [`docs/`](docs/) | `how-tor-tools-works.pdf`, `release-pipeline.pdf`, and a string-category reference (`string_categories_from_xml.md`, `string_category_mapping.json`). |
| [`scripts/`](scripts/) | [`build-release.sh`](scripts/build-release.sh) builds the release folders. `ParseCategories.cs`, `ParseStringCategories.csx` and `ParseCategoriesApp/` are old one-off tools that produced the string-category reference; they are not part of the build. |
| [`tests/TORTools.Core.Tests/`](tests/TORTools.Core.Tests/) | xUnit tests (with FluentAssertions) for the shared engine: XML round-trips, the document store, localization, sprite packing. |

## 3. How it fits together

### 3.1 One engine, two programs

```
  Desktop editor (App)          MCP server (Mcp.Host)
        \                              /
         \______ TORTools.Core ______/
                     |
     schemas/   data/   workspace.json
                     |
   TOR_Core / TOR_Armory / TOR_Environment  (the mod's XML files)
```

Both programs read and write the **same files on disk** with the same engine. They do
not talk to each other. This matters: see gotchas 1 and 2.

### 3.2 Schemas

When a file is opened, the engine finds its schema in `schemas/` by file name. The schema
decides which columns appear, their order and width, dropdown values, which fields link to
other files, and what counts as an error.

Both programs find `schemas/` by walking up from their own folder. The release folders carry
their own copy (`release/schemas/` etc.), copied there by the build.

### 3.3 Workspace: finding the mod files

The "workspace" is four folder paths:

| Path | Example |
|---|---|
| Bannerlord | `C:\path\to\Mount & Blade II Bannerlord` |
| TOR_Core | `...\Modules\TOR_Core` |
| TOR_Armory | `...\Modules\TOR_Armory` |
| TOR_Environment | `...\Modules\TOR_Environment` |

**Saved config.** `workspace.json`, shared by both programs:

- Windows: `%APPDATA%\TORTools\workspace.json`
- Linux: `~/.config/TORTools/workspace.json`

Nothing in the tool writes this file today; create it by hand if you need it. Key names are
case-sensitive:

```json
{
  "BannerlordPath": "C:\\path\\to\\Mount & Blade II Bannerlord",
  "TorCorePath": "C:\\path\\to\\Modules\\TOR_Core",
  "TorArmoryPath": "C:\\path\\to\\Modules\\TOR_Armory",
  "TorEnvironmentPath": "C:\\path\\to\\Modules\\TOR_Environment"
}
```

**Auto-detect.** If there is no saved config, the program walks up from its own folder.
It stops at a folder named `Modules`, or at a folder that has both `Modules` and
`bin\Win64_Shipping_Client` (the Bannerlord install). It then looks for `TOR_Core`,
`TOR_Armory` and `TOR_Environment` inside `Modules`. So if this repo is checked out as
`Modules/TOR_Tools`, everything is found with no setup.

**Who uses what:**

- Desktop editor: saved config, else auto-detect.
- MCP server: each path is chosen on its own, highest first:
  **command line > environment variable > saved config > auto-detect**.
  So `--tor-core` alone changes only TOR_Core.

## 4. The MCP server

### 4.1 What MCP is

MCP (Model Context Protocol) is a standard way for an AI assistant such as Claude to use
outside tools. Our MCP server is a small program that offers "tools" like
`query_entries` or `update_entry`. Claude calls them to read and edit the mod's files.

### 4.2 How it runs

- It uses **stdio transport**: Claude starts the program itself and talks to it through
  its standard input and output (stdin/stdout). You never start it by hand.
- Messages on stdout are JSON-RPC (the protocol's message format). Anything else printed
  there breaks the connection. So `Program.cs` sends all `Console.WriteLine` output to
  stderr, and the log goes to stderr or a log file.
- At start-up it prints (to stderr) one line per workspace path, with where the value came
  from, e.g. `[MCP] TorCorePath = C:\path\to\TOR_Core [CommandLine]`. A path that does not
  exist is marked `ERROR`. If a path overrides a different value in the saved config, it
  says `overrides saved config: ...`.
- Every edit is **saved to disk at once**.

### 4.3 Tools (37 registered)

| Group | Tools |
|---|---|
| Files | `list_files`, `get_schema` |
| Query | `query_entries`, `describe_file`, `distinct_values`, `aggregate`, `search`, `find_references` |
| Entries | `get_entry`, `create_entry`, `update_entry`, `delete_entry`, `duplicate_entry` |
| Checking | `compare_entries`, `validate` |
| Strings (10) | `strings_get`, `strings_query`, `strings_search`, `strings_add`, `strings_update`, `strings_delete`, `strings_list_tags`, `strings_by_category`, `strings_list_categories`, `strings_by_tag` |
| Translation (6) | `translation_list_languages`, `translation_list_files`, `translation_get_sheet`, `translation_validate`, `translation_repair`, `translation_search` |
| Settlements | `settlements_list`, `settlements_add_location` |
| Textures | `tpac_list_textures`, `tpac_extract`, `tpac_sprite_search` |
| Sprites | `pack_sprites` (builds sprite sheets and writes into a module folder) |

`Tools/ScenesTools.cs` defines five more (`scene_list`, `scene_summary`, `scene_entities`,
`scene_scripts_by_prefab`, `scene_distance`), but they are **not registered** in
`Program.cs`, so Claude cannot see them. Add `.WithTools<ScenesTools>()` to turn them on.

`tor_strings.xml` is meant to be edited only through the `strings_*` tools.

### 4.4 Connecting Claude

Use the pre-built server in `release-mcp/` (Windows) or `release-linux-mcp/` (Linux).

**Claude Code:**

```bash
claude mcp add tortools -- "C:\path\to\TOR_Tools\release-mcp\TORTools.Mcp.Host.exe"
# optionally point at a specific checkout:
claude mcp add tortools -- "C:\path\to\TOR_Tools\release-mcp\TORTools.Mcp.Host.exe" --tor-core "C:\path\to\TOR_Core"
```

**Claude Desktop** (`claude_desktop_config.json`; note the doubled backslashes):

```json
{
  "mcpServers": {
    "tortools": {
      "command": "C:\\path\\to\\TOR_Tools\\release-mcp\\TORTools.Mcp.Host.exe",
      "args": ["--tor-core", "C:\\path\\to\\TOR_Core"]
    }
  }
}
```

On Linux the program is `release-linux-mcp/TORTools.Mcp.Host`.

### 4.5 Options

| Option | Environment variable | Meaning |
|---|---|---|
| `--bannerlord <dir>` | `TORTOOLS_BANNERLORD` | Bannerlord folder |
| `--tor-core <dir>` | `TORTOOLS_TOR_CORE` | TOR_Core folder |
| `--tor-armory <dir>` | `TORTOOLS_TOR_ARMORY` | TOR_Armory folder |
| `--tor-environment <dir>` | `TORTOOLS_TOR_ENVIRONMENT` | TOR_Environment folder |
| `--verbose`, `-v` | `TORTOOLS_VERBOSE=true` (or `1`, `yes`) | Turn on detailed logging (off by default) |
| `--log-file <path>` | `TORTOOLS_LOG_FILE` | Where the verbose log goes. Default: `.logs/mcp.log` in the TOR_Tools checkout |
| `--quiet` | | Force logging off |
| `--help`, `-h` | | Print usage and exit |

Both `--flag value` and `--flag=value` work. A bad option is ignored, never fatal.

## 5. Building, release folders, git hooks

### 5.1 For developers

You need the .NET SDK (the projects target `net10.0`; a newer SDK is fine).

```bash
dotnet build src/TORTools.App/TORTools.App.csproj           # build the editor
dotnet run --project src/TORTools.App/TORTools.App.csproj   # run the editor
dotnet build src/TORTools.Mcp.Host/TORTools.Mcp.Host.csproj # build the MCP server
dotnet test tests/TORTools.Core.Tests                       # run the tests
```

`TORTools.slnx` does not include the MCP server project, so building the solution skips it.

### 5.2 Release folders (for non-programmers)

The four `release*` folders hold ready-to-run, **self-contained** builds: they include the
.NET runtime, so users do not need to install .NET.

| Folder | Program | Platform |
|---|---|---|
| `release/` | Desktop editor (`TORTools.App.exe`) | Windows x64 |
| `release-mcp/` | MCP server (`TORTools.Mcp.Host.exe`) | Windows x64 |
| `release-linux/` | Desktop editor (`TORTools.App`) | Linux x64 |
| `release-linux-mcp/` | MCP server (`TORTools.Mcp.Host`) | Linux x64 |

Their DLLs, executables and native libraries are stored with **Git LFS** (Large File
Storage: git keeps a small pointer and fetches the real file separately). The rules are in
[`.gitattributes`](.gitattributes). Install Git LFS before cloning.

To start the editor, double-click [`TOR_Tools.bat`](TOR_Tools.bat) (Windows) or run
[`TOR_Tools.sh`](TOR_Tools.sh) (Linux). These are just shortcuts: the real program is buried
among about 250 files, and a Windows `.lnk` shortcut would store an absolute path.
Starting `release/TORTools.App.exe` directly works too.

The release programs find the `data/` folder at `../data`, so they expect to sit inside a
TOR_Tools checkout. Copying a release folder elsewhere on its own loses `data/`.

**Linux requirements:** x64 only, glibc 2.34 or newer (Ubuntu 22.04+, Debian 12+,
Fedora 35+, RHEL 9+). No musl / Alpine. The bundled 3D libraries need this.

### 5.3 Building the release folders

```bash
bash scripts/build-release.sh                              # all four
bash scripts/build-release.sh release-linux release-linux-mcp   # just some
```

Works in Git Bash on Windows or any Linux shell. Each folder is deleted and rebuilt. The
script passes `-p:IncludeSourceRevisionInInformationalVersion=false` and
`-p:ContinuousIntegrationBuild=true`, so the output contains no commit id and no local
paths. Rebuilding unchanged code then gives identical files, and git sees no change.

[`build-release.bat`](build-release.bat) is the **old** builder: Windows only, `release/`
only, no determinism flags. It is left in place but should not be used.

### 5.4 `Directory.Build.props`

Applies to every project. It does two things:

1. **Pins the bundled .NET runtime** (`RuntimeFrameworkVersion` 10.0.16) for self-contained
   builds only. Without it, each builder bundles whatever runtime their SDK has, and one .NET
   patch update (10.0.15 to 10.0.16) once rewrote about 900 files. Raising this number is a
   deliberate step and must come with rebuilding all four folders in the same commit.
2. **Turns on the git hooks** the first time you build: it runs
   `git config core.hooksPath .githooks`. Skipped outside a git checkout and when `CI=true`.
   It never fails the build.

### 5.5 Git hooks (`.githooks/`)

- **`pre-commit`** keeps the release folders up to date:
  - Does nothing if `SKIP_RELEASE` is set, or if the commit does not touch `src/` or `schemas/`.
  - Refuses to run if `src/` or `schemas/` have changes that are not part of the commit
    (edited-but-unstaged files, or new code files not added), because the build reads from
    disk. It suggests `git stash push --keep-index -- src schemas`.
  - Needs `dotnet` (the SDK, not just the runtime) on the PATH.
  - Runs the tests (`dotnet test tests/TORTools.Core.Tests`) and stops the commit if any fail.
  - Runs `scripts/build-release.sh`, stages all four folders, and marks the Linux programs
    and `TOR_Tools.sh` as executable.
  - Skip once (tests and rebuild): `SKIP_RELEASE=1 git commit ...`
- **`pre-push`, `post-checkout`, `post-commit`, `post-merge`**: the standard Git LFS hooks.

The full story is in [`docs/release-pipeline.pdf`](docs/release-pipeline.pdf).

## 6. Known gotchas

Read this before relying on the tool. These have all bitten someone.

### Editing the same files from two programs

1. **The desktop editor reloads a file when it changes on disk, and throws away unsaved
   edits.** `FileTabViewModel` watches each open file (`SetupFileWatcher` /
   `OnFileChangedExternally` / `ReloadFile`) and reloads without asking. If Claude edits a
   file through MCP while you have unsaved changes in that file, your changes are lost.
   Save first, or close the tab.
2. **The MCP server never re-reads a file once it has loaded it.** `StandaloneDocumentStore`
   caches each file on first use and keeps that copy for the whole session. If the file then
   changes on disk (you save in the editor, `git checkout`, `git pull`), the server's **next
   edit writes its old copy back**, wiping the newer changes. Fix: restart the MCP server
   after outside changes (in Claude Code run `/mcp` and reconnect, or start a new session).
3. **MCP edits save at once, have no undo, and are not checked.** `update_entry`,
   `create_entry`, etc. do not validate against the schema. Undo means git. Ask Claude to run
   `validate` after edits, and review `git diff`.
4. **Two copies of the mod on one machine is normal** (e.g. Steam's `Modules` folder and a
   dev folder). Check the MCP server's start-up report to see which copy it is editing. If
   there is no `workspace.json`, auto-detected paths are labelled `[SavedConfig]` in that
   report, because loading a missing config falls back to auto-detect.

### Building and the release folders

5. **Line endings change the compiled output.** A file with multi-line text in it (for
   example the help text in `StartupOptions.cs`) compiles differently with CRLF (Windows
   style) and LF (Linux style) line endings. So machines with different git `core.autocrlf`
   settings produce different `TORTools.*` DLLs, and a few files per release folder flip
   back and forth. Not fixed yet; a `.gitattributes` rule giving `*.cs` one fixed line
   ending would fix it.
6. **Shell scripts and git hooks must use LF line endings.** Bash breaks on CRLF.
   `.gitattributes` enforces this for `*.sh` and `.githooks/*`.
7. **Hooks are not turned on by cloning.** The first build turns them on (5.4). Anyone can
   skip them with `--no-verify`, and GitHub's web "merge" and "update branch" buttons never
   run them. So after a web merge the release folders may be behind the code: rebuild with
   `scripts/build-release.sh` and commit.
8. **Raising the pinned runtime rewrites hundreds of files.** That is expected; do it on
   purpose and rebuild all four folders in the same commit (5.4).
9. **Release files are in Git LFS, and are many small files on purpose.** Publishing as one
   single big file was considered and rejected: every commit would then store a new
   400-500 MB of LFS data.
10. **Do not put other repos inside this one.** A stray `TOR_Core` clone once sat in
    `src/TORTools.Core/TOR_Core/`; the .NET build picks up every `.cs` file under a project
    folder, so it can pull the mod's code into our build. The mod repos belong elsewhere and are found through the
    workspace settings.

### Code rules

11. **The MCP server must never write to stdout.** It breaks the protocol (4.2). Engine code
    uses `Console.WriteLine` in many places; this is safe only because `Program.cs`
    redirects it to stderr first. Keep that line first.
12. **Never hardcode schema knowledge in C#.** Put it in `schemas/`.
13. **Saving must keep the file's layout** (indentation, attribute order, comments) so diffs
    show only real changes. Use `XmlDocumentService`.
14. **`shutdown.signal`:** the desktop editor closes itself when a file named
    `shutdown.signal` appears five folders above the program. In a normal debug build
    (`src/TORTools.App/bin/Debug/net10.0/`) that is the repo root. It lets a script or Claude
    stop a running dev copy of the editor.

## 7. Where else to look

| Where | What |
|---|---|
| [`docs/how-tor-tools-works.pdf`](docs/how-tor-tools-works.pdf) | Plain-language guide to the whole tool and the MCP server. |
| [`docs/release-pipeline.pdf`](docs/release-pipeline.pdf) | How the release folders stay up to date. |
| [`.claude/CLAUDE.md`](.claude/CLAUDE.md) | Instructions for Claude: rules, XML patterns, project phases. It is tracked even though `.claude/` is in `.gitignore`. Partly outdated: it says .NET 8 / Avalonia 11 (now .NET 10 / Avalonia 12), its folder tree is incomplete, and it points to planning documents on another machine. Where it disagrees with this file, trust the code. |
| [`schemas/`](schemas/) | The definitive list of fields for each mod file. |
