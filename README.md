<div align="center">

<img src="assets/logo-256.png" width="112" alt="Clockwork">

# Clockwork

**Put the repetitive parts of your PC on autopilot**

Auto-launch your apps at login · timed reminders · one tap to run a whole routine

**[⬇ Download for Windows](https://github.com/rockbenben/Clockwork/releases/latest)** — see the release assets for available packages

<a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-green.svg" alt="License: MIT"></a> <a href="https://github.com/rockbenben/365opensource"><img src="https://img.shields.io/badge/365%20Open%20Source%20Plan-%23020-3466b2" alt="365 Open Source Plan #020"></a>

</div>

<div align="center">

**English** · [简体中文](README.zh.md) · [繁體中文](docs/i18n/README.zh-Hant.md) · [日本語](docs/i18n/README.ja.md) · [한국어](docs/i18n/README.ko.md) · [Deutsch](docs/i18n/README.de.md) · [Español](docs/i18n/README.es.md) · [Français](docs/i18n/README.fr.md) · [Italiano](docs/i18n/README.it.md) · [Nederlands](docs/i18n/README.nl.md) · [Português](docs/i18n/README.pt.md) · [Русский](docs/i18n/README.ru.md) · [Türkçe](docs/i18n/README.tr.md) · [Tiếng Việt](docs/i18n/README.vi.md) · [ไทย](docs/i18n/README.th.md) · [Bahasa Indonesia](docs/i18n/README.id.md) · [हिन्दी](docs/i18n/README.hi.md) · [العربية](docs/i18n/README.ar.md)

</div>

![Clockwork startup list configured with shared action references](assets/screenshot.png)

The action editor separates **General** (with clickable icon preview, composite step preview, and **Advanced settings** collapsed by default unless configured) and **How to trigger this action** (cards for shortcuts, startup, panel, and gesture entries plus a direct **Show in tray menu** switch). In the composite designer, selecting a step opens its inline **Step parameters** inspector with ordinary controls by default and per-field `{x}` binding toggles (plus a separate pop-out dialog on double-click), inline **Add to this branch** buttons on flow blocks, and direct **▶ Run** / **View last trace** buttons in the bottom bar; turn on **Advanced tools** to reveal variables, subprograms, and debugging. Choose **Done editing** to return to the action editor, then **Save and close** to save. Search for steps by name or by an option such as Lock screen. See [Editing and trial runs](docs/USAGE.md#editing-and-trial-runs) and the [step quick reference](docs/USAGE.md#step-quick-reference).

The desktop interface opens wider with a persistent left navigation rail hosting Startup list, Scheduled tasks, Action library, Action hotkeys, Quick panel, Mouse gestures, System startup items, Ports, and Settings as peer pages. **Settings** stays visible when the other destinations scroll. The interface uses single-row toolbars, inline run and edit buttons, and grouped Fluent settings cards. Action hotkeys, Quick panel, and Mouse gestures keep pending edits when the library changes, including a shortcut you are still recording. Light mode pairs a soft cool-gray canvas with crisp white cards, and dark mode uses layered charcoal surfaces. See [Navigation and appearance](docs/USAGE.md#navigation-and-appearance).

## What it does

WPF UI Fluent controls unify navigation, forms, lists and settings, with wider editors and layouts that fit small screens. Use the native title bar to move, maximize or snap the main window and action editors.

Use Ctrl+F to focus search and Esc to clear it in Actions, gesture rules, system startup items, ports and template management. Step and field tooltips explain terms such as window handle and dictionary with examples.

Compact fields show complete text lines; long messages scroll and button captions wrap. Input and selection dialogs offer Help when instructions are available.

The icon picker keeps its action buttons visible on short displays. Trial results wrap below the editor controls.

Action-library monitor steps return typed device/work-area tables and support DDC/CI brightness with readback, per-monitor failure results and an interactive brightness OSD. Internal-display mapping remains in progress. See [Monitors](docs/USAGE.md#monitors-and-hardware-brightness).

Process steps query a name or PID, return typed PID lists and start times, and read the foreground process. A missing process is distinct from a failed information query. See [Process information](docs/USAGE.md#process-information).

Action notification buttons can paste text, files or decoded images, type literal text, send a key sequence or reveal a path in Explorer. Action buttons pass their raw input to a new run. A notification’s “run again” button looks up the original action by ID when clicked. Input uses the existing foreground guards, and click failures stay visible on the card. See [Action notifications](docs/USAGE.md#action-notifications).

Composite actions can run or open targets with working-directory, window, environment and waiting options. Bound console/exit outputs automatically wait; stdout and stderr are captured separately. Simple launch actions reuse the same process pipeline. See [Run or open](docs/USAGE.md#run-or-open).

Local system commands use the same action parameters and output bindings, with explicit confirmation and unattended rules. See [Local system operations](docs/USAGE.md#local-system-operations). [Smart open text](docs/USAGE.md#smart-open-text) recognizes URLs, paths, magnet links and registry keys from a bound text value.

Composite actions support typed DataTable variables with column settings, computed columns and row iteration as objects or dictionaries. Tables use explicit JSON text for durable state. See [Table variables](docs/USAGE.md#table-variables).

Action-library audio steps list/read devices and bind selection results to mute, volume or default-device controls. Volume uses 0–1; default setting requires an Active endpoint and the Windows policy interface. Playback supports built-in alerts, local files, system speech and optional waiting, with a separate 0–4 playback gain. See [Play sound](docs/USAGE.md#play-sound) and [Audio devices](docs/USAGE.md#audio-devices).

Action-library flows can map an explicit or previously read browser URL to its local source file, open it, reveal it in Explorer or return its path. The step edits the shared site table and reports failures through named outputs. See [URL to local source file](docs/USAGE.md#url-to-local-source-file).

Composite actions can read the current browser URL through guarded address-bar copying, bind the URL and success flag, and handle failure with If. This action-library step uses the documented fallback while no browser extension is connected; it can change the clipboard. See the [user guide](docs/USAGE.md#current-browser-url).

Action-library user selection supports single/multiple choices, typed dictionary options, filtering, named outputs and If branches. Context/global operations return values; manual DIP bounds and position/size memory during a run or across saved-action runs are supported. A new selection window can replace an existing one with the same identifier. See the [user guide](docs/USAGE.md#user-selection).

Action-library clipboard writes support automatic text/image selection, HTML with a plain-text fallback, RTF, CSV, custom formats, and current/history clearing. PNG/DIB image reads feed typed variables, If and image writes. Image variables use frozen snapshots and have no default values.

The action library can check a key’s state or press and release it separately. Use **Send a key combination** to record a shortcut such as Ctrl+F and set how long to hold or repeat it. Use **Send keys in sequence** with `^f{ENTER}` to press Ctrl+F followed by Enter. The action library can send literal text to the current window by clipboard paste or Unicode typing, with mode-specific delays, optional trailing Enter and a Windows clipboard-history exclusion request. The action library also supports key-press/all-keys-released waits, optional keyboard interception, injected-input filtering, release duration and a small click-through prompt. Timeout results can feed If. Window-event waits support query filters or a stable window handle, five conditions and structured outcomes with thirteen typed outputs. Window information adds live/pre-panel pointer targets, an interactive picker, direct/descendant searches, physical bounds and dynamic child details. Twelve direct window operations add movement, Z-order, show/foreground/close, process termination, opacity and managed border colors; similar-window modes add stable switching, batch close/minimize/restore and typed counters; edge auto-hide now adds persistent ownership, delayed hiding and restoration, with external display validation still pending.

The Action library shares saved definitions between quick-panel entries and global hotkeys. In the workflow editor, target pickers show IDs only for actions that share a name. Simple actions can launch a program or open a file/folder, with program arguments and working directory kept separate; frozen scheduled copies remain independently editable. Its editable Search selection sample binds typed variables and selection outputs to If / Else, then searches or opens the homepage. Repeat and Each support nested loop bodies, Break, Continue and Stop. `$=` expressions calculate variable defaults and parameters, including dynamic If and loop conditions, with field and source-position diagnostics. Text flows can split and join lists, replace literal or regex patterns, and extract match groups and .NET match objects. Process text adds 39 operations for slicing, padding, whitespace and line handling, encodings, hashes, JSON and Chinese numbers. Integer/date variables feed five-argument formatting and four-output text counts. JSONPath extraction provides five outputs and reusable raw objects for loops and expressions. Dictionary variables support typed values, eleven key/query operations and expression indexing. Assign converts values and copies list/dictionary containers; lists also accept multiline text. Clipboard text reads support five formats, custom encodings, HTML fragments and cancellable retries. Per-instance wait windows support buttons, progress, updates and cancellation; clipboard-change waits and long delays can end when that window closes. Local and public subprograms provide reusable steps with independent variables, input/output bindings and scoped returns. Reference queries show callers and entries before deletion. Actions can call others by ID or unique exact name, pass a command parameter, wait for a return value or continue asynchronously, and stop or count running instances. Startup rules can call actions in order with parameters and appear in manual-rerun confirmation. Scheduled tasks can run saved actions silently or after reminder confirmation, with raw parameters and separate completion reporting. Composite actions can create durable appointments by reference, independent body copy or an inline step block with selected captured inputs, using preset recurrence/event rules or runtime timing selection; Delay remains an interruptible in-session wait. Gesture rules share shapes across global and program scenes, with overrides, blocking and cancellable delays. Panel locations are organized by global or program scene and group, with independent parameters, titles and click counts even when they share an action. Test the draft and save it to update all entries; remove entries independently. See the Action library section in the user guide.

Action notes and run options are shared by references. Prevent simultaneous instances blocks overlapping calls to the same definition; Ignore when stopping running actions preserves resident instances during bulk stop. Targeted stop, cancellation, timeout and application exit still apply. See [Action library](docs/USAGE.md#action-library).

Scripts can query running actions, stop selected or other instances, set action badges, persistent corner icons and additional menus, show action context menus, and call actions or public subprograms through `qk.Actions`; see [the action guide](docs/USAGE.md#action-library). Fixed `[ActionMenu]` methods run independently of Main and can be tried from the editor’s Run entry selector. Clipboard, Selection, Img and the two Explorer-path Files methods expose typed error codes, the member name and the original cause. Log and Wait also expose typed errors with their unprefixed member names. Window/context properties and input, return and preparation diagnostics identify their member or phase. Whole-action returns follow the same output encoding after background completion. Statically bound root and Actions/Clipboard/Selection/Files/Img method failures and the supported Img/Win/Ctx property reads retain their source location across helper evaluation.

Schedule one of six power operations or choose a saved action from the library. The dialogs are ready for keyboard input as they open. Window shortcuts can target a process and window title before sending your chosen keys. Bind a shortcut directly to **Launch or switch window** to open, activate or minimize its own target. Shortcuts, gestures and panel tiles let you choose a built-in action or a template and edit its arguments in place. Choose **Save as action template** to name a reusable setup or workflow, then select **Use action template** from other entries. Upgrades keep shared action IDs, so existing shortcuts and external commands continue to reach the same action. Scheduled independent copies keep their saved steps. **Quick search** can use selected text, prompt when the selection is empty and send the query to a custom search engine. Action and template forms also expose process lists and break reminder intervals.

Right-click a panel position and choose **Schedule…** to make an appointment with its parameter. A shared action resolves at trigger time. A direct launch copies the program and delay into the task. View or cancel it in **Scheduled tasks**.

Composite actions can compose a **Schedule execution** block with delays, questions, loops, and calls to other actions. Its child steps become an independently manageable task, with an optional delay, runtime time chooser, or recurring rule.

- 🚀 **Startup list** — choose a built-in action, a template, a direct operation or a shared library action. Set its parameters, weekdays, time window and delays before and after running. Creating an inline composite action opens the step designer before you save the entry.
- ⏰ **Scheduled tasks** — Choose **New scheduled task**, type a reminder, and save. The default is a one-off reminder an hour from now. Even with an empty library, you can pick the first step, such as opening a website, then choose Notepad from **Common apps…**. You can also open files or folders and add waits. The suggested name follows the step order. You can switch between a popup and a silent action while editing and keep both text drafts. Built-in actions and templates accept task-specific parameters. Set a trigger delay in seconds or a delay after the action in milliseconds. You can also schedule saved actions in the order you choose. Tasks can run on unlock or wake. Tray quick reminders offer 5–60 minutes.
- 🎛️ **Action library** — the page opens in **All actions**, with a quick-preview card on wider screens showing description, triggers, workflow steps, and direct Edit/Run buttons. Use the usage filter to narrow the list, or choose **Overview** for a shorter view with visible and total counts, panel groups and **Called by workflows**. **View all** clears the search and returns to the full list. Create, edit or copy composites. Choose **Combine into one action** to check off saved actions and arrange their run order. Panels, hotkeys, startup and scheduled tasks use the same runtime. Select **Show in tray menu** for a tray entry. Variables, parameter bindings, If/Else and loops provide the data flow. Included templates cover Focus, Meeting, search, line-by-line input and local source mapping.
- 🧹 **System startup items** — everything on your PC that auto-starts, in one list: switch off what you don't need (disabled, not deleted) or select it and use **Take over into Startup List**. To delete an entry, use its context menu.
- 🔌 **Ports** — every TCP port being listened on, with the process holding it and the project it came from: double-click a row to open `localhost:3000` in your browser, right-click to free the port, ending every process holding it along with their children. By default only services started from your own project directories show up, so the dev server you forgot to stop is not buried under chat apps and system services.
- ⚡ **Quick panel** — press `Ctrl+Alt+Space` to open. **Pinned globally** sits above the current app’s groups, with **Common** available in every app. Click the group name on the gray strip to switch groups while keeping the lower grid at the same height. The arrow appears on hover or keyboard focus. Drop a tile into a specific empty cell or move it between Pinned globally and Common. Empty cells are preserved and drops save immediately. Press `/` or Ctrl+F to focus search. Search by action name, tile title, description, scope, group or target. Hover over a tile for its full title and location. The manager shows pinned tiles above the current Common or app group. Drag directly between the pinned and Common grids, edit tiles in the inspector that moves below the grids on narrow windows, with a draggable divider, or use the mouse wheel to switch lower groups at the scroll edge. A tile can launch a program with a delay or link to a shared action. Creating a composite action from Quick panel or from Panel locations in the action editor opens the step designer directly. Use **Common apps…** to fill in program names such as PowerShell or Command Prompt. Each tile has its own title, icon, input parameter, delay after running and click count. Open **Settings** in the manager to configure the hotkey, middle-button shortcut and appearance.
- 🖱️ **Mouse gestures** — add a rule by drawing a stroke, selecting an action and saving. Creating a composite action for a rule opens the step designer directly. Combine up to 24 segments in eight directions. Pick a running window to create a program-specific scene. Program overrides can block inheritance or be deleted to restore it. The master switch defaults to off. While listening, pause about 0.2 s before right-dragging. When click replay stalls, new right and middle clicks pass through.

> **Stop anytime** — the stop button in the top-right bar (it only shows while something is running), tray → **Stop running actions**, or the global panic hotkey (default `Ctrl+Alt+Q`). Long waits are cut short, not waited out.

Composite actions now support session breakpoints, F10/F11/Shift+F11 stepping, paused variable summaries and in-memory execution reports. Debugging runs real actions; parallel regions explicitly run without serial stepping. See the [usage guide](docs/USAGE.md).

Action-library panel positions support right Shift-click for parameter-recording runs; use `--debug-action` for the same mode from the command line. Called-action debug flags produce reports for the selected invocation and its descendants.

## Works with

| Aspect | Detail |
| --- | --- |
| **System** | Windows 10 / 11, x64 |
| **Install** | x64 installer or x64 / ARM64 portable ZIP |
| **Admin** | For **Start at login as administrator** and steps you mark **Run as administrator** |
| **Your setup** | `clockwork.settings.json` + `clockwork.actions.json` next to the exe (or `%APPDATA%\Clockwork\` if that folder was read-only on first run; it stays wherever it landed) — nothing leaves the machine |
| **Interface** | 18 languages and a dark / light theme. Language and theme follow Windows on first run. The theme follows Windows live when selected |

Settings → Export settings creates one `clockwork.backup.json` containing both configuration and the action library. Import accepts this complete backup format; earlier configuration formats and raw individual data files are not converted.

Basic actions include URLs, programs, files, folders, volume, keys, window operations and local system operations. Startup entries set weekdays, time windows and delays. Scheduled tasks set their own schedules.

On startup, supported v3 `clockwork.settings.json` files are automatically upgraded into settings and an action library, preserving the original bytes in `clockwork.settings.json.v3.bak`. Startup-only operations are saved with their entries. Shared actions and edited entries keep their existing links. Saving the action library omits empty metadata and other optional defaults. Program actions retain their administrator option. At login, only actions marked **Run as administrator** can inherit Clockwork's elevated token. Unsupported legacy content stays intact. See [Settings](docs/USAGE.md#settings) for migration limits, log troubleshooting, and recovery.

Open **Action hotkeys** in the sidebar to browse bindings by held prefix (F1, F2, and so on), or search by shortcut or action name. Configure a file, URL, folder or program, append steps, or choose a library action. Direct actions belong to their binding. Legacy F-key folder mappings are editable here, with shortcut files resolved to their final targets. Open shortcuts from an individual action to edit just its bindings. Each binding can apply globally or to a specific app. Set up abbreviations in **Settings → Keyboard and input → Text expansion**. [Keyboard assistant guide](docs/USAGE.md#keyboard-assistant)

**Limits.** Update checks guide installed copies to the release Setup and download verified updates for portable copies. **Check for updates on startup** in **Settings** is off by default. Sandboxed launchers block send-keys, mouse actions, window actions, activate-if-running and volume (you get a clear notice; plain "launch program" still works).

## Getting started

1. Download from [Releases](https://github.com/rockbenben/Clockwork/releases).
   - **`Clockwork-<version>-setup.exe`** is the per-user x64 installer with the runtime included. Run its uninstaller as the installing user. Cancelling the uninstall confirmation preserves login startup. Uninstall requests UAC only to remove an administrator startup task belonging to this installation.
   - **`Clockwork-<version>-win-{x64,arm64}.zip`** is the self-contained portable edition. Choose your architecture and unzip it.
   - **`Clockwork-<version>-win-{x64,arm64}-needs-dotnet10.zip`** is the compact portable edition. Install the matching [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) first.
2. Double-click to open Settings. Reminder samples start disabled, and the gesture master switch is off. In the **Action library**, double-click a template to create an independent action. Adjust its parameters and use **Run** to try it before saving.
3. In **Settings → Start at login**, choose **Standard startup** or **Start at login as administrator**, then click **Apply**. Both run the list after login. Administrator startup changes may prompt for consent from the same administrator account.

It then sits in the tray: double-click the icon to open the window, and the window's close button only hides it again. Quit for real from the tray's right-click **Exit**.

> [!IMPORTANT]
> **The exe isn't code-signed**, so SmartScreen shows "Windows protected your PC" on first run — click **More info → Run anyway**. Some antivirus may flag it too, because writing registry Run keys and scheduled tasks is exactly what a startup manager does and also what malware does; there is no way to tell those apart from the outside. If you'd rather not take that on faith, [build it yourself](CONTRIBUTING.md) — same result, your own binary. Every release also ships a `SHA256SUMS.txt` and a GitHub build attestation: `gh attestation verify <file> -R rockbenben/Clockwork` proves a download was built by this repository's CI, not on someone's laptop.

**Full guide** — every field, every edge case: [English](docs/USAGE.md) · [中文](docs/USAGE.zh.md)

## Tips

- **Edit saved actions** from the Action library. Right-click an action to copy its external run command. Reminders can link to a shared action or keep a private body.
- **Reorder list rows** by dragging. Use the composite editor’s move controls to arrange steps and blocks.
- **Try the draft before saving.** Save the library to publish the definition to its shared entries.
- **Duplicate for an independent body.** Panel, hotkey, startup and gesture references can be removed separately; referenced definitions list their dependencies before deletion.
- Double-clicking `Clockwork.exe` only opens the window; it does **not** re-run the startup list. Use the tray's **Rerun startup list** for that — it lists enabled actions for confirmation and checks each entry’s configured days and times when running.

Declare variables in the composite editor and bind module inputs and outputs to them. Use `$=` for expressions and User input for runtime questions. Diagnostics identify failed steps; expression errors also include the field and source location.



## About the 365 Open Source Plan

Project **#020** of the [365 Open Source Plan](https://github.com/rockbenben/365opensource) — one person + AI, 300+ open-source projects in a year.

[Submit your idea →](https://365.aishort.top/) · [Discord](https://discord.gg/PZTQfJ4GjX) · [Telegram](https://t.me/aishort_top)

The step editor groups commands by purpose and places the main parameters before the optional label. Longer descriptions appear after selection or on hover.

Composite actions can read selected Unicode text, RTF, HTML or CSV, with success, content, URL encoding, source URL and HTML-fragment outputs. An optional UI Automation mode reads selected text without touching the clipboard; action parameters can bypass selection retrieval. See [Usage](docs/USAGE.md) for behavior and limits.

File-selection actions read Explorer/desktop selections, fall back to copying when needed, and can change the selection in an existing Explorer view using names, paths, regex or pinyin rules. Scripts reuse retrieval through `qk.Selection.GetFiles()`.

Explorer-path actions read the current, open and recently visited locations, or navigate an existing Explorer tab. Scripts use `qk.Files.GetExplorerPath()` and `SetExplorerPath()`; recent-path tracking stays in memory for the current session.

Actions can define nested context-menu commands in the action library. Selecting a custom item runs that same action with a fixed parameter; the call module can also display the menu. See [Usage](docs/USAGE.md) for the text format and current icon-rendering limits.

Choose **Action library → More → New script** to edit, check and run C# source. Ctrl+F / Ctrl+H find and replace literal text; replacements support Undo and remain in the draft. Left-margin markers fold multiline code blocks without changing the source. Ctrl+Space offers bound symbols; hover and Ctrl+Shift+Space show actual declarations and call signatures. Required interactive Main parameters open a form, and results/logs stay in the editor. Source changes enter the library draft before its final save; panel and hotkey references share that saved definition. Use Information → Action data on a panel tile, or Action data in the library, to inspect and clear that action’s state. The Steps page can create/edit variables with separate confirmation and read-only inspection during debugging. Composite variables also support explicit C# types with strict assignments, optional Any type hints and local expression completion. State variables can retain values across runs; State storage and scripts share local JSON/text state, including run-local draft overlays, clipboard text/formats/files/images, native Ctx snapshots and selected-text copying with conditional clipboard restoration. Reference queries identify constant action/public-subprogram targets and keep uncertain paths visible. Unbraced if/else and using bodies support statement breakpoints; while/do/for conditions can pause on each test, including the final false test, and for iterators pause before each effect. F9 sets session-only source breakpoints; F5, F10, F11, Shift+F11 and Ctrl+F10 continue or step with read-only variables and call stacks. Failed target-window restoration keeps execution waiting. Right-click a breakpoint to set a $= condition or a literal log message. Scripts support Process.List / ListUsage and normal-permission Start / Open / Run, with separate output streams and cancellable waits, plus current-session Kill with protected-process checks. Remaining script APIs and finer source points are in progress.

Composite actions also provide standard and custom message boxes with named results, dynamic parameters and cancellation. Custom Markdown rendering stays offline; icon coverage and presentation limits are described in the [user guide](docs/USAGE.md#message-or-confirmation).

Composite actions can collect text, multiline text, numbers or dates, with dynamic defaults, validation and named outputs for the next condition. File and folder tools, save-path selection, an editor and subprogram tools can fill or replace the input. See [User input](docs/USAGE.md#user-input) for cancellation, regional formats and tool coverage.

Composite actions can also show asynchronous notifications with position, duration, duplicate control, click buttons and tray history replay. See [Action notifications](docs/USAGE.md#action-notifications) for supported operations and remaining coverage.

Action-library hotkey rules support Global and program scenes. Local rules override the same global key; disabling them blocks inheritance, while deleting them restores it. Multiple matches offer a choice. Edit rules and raw input parameters under **How to trigger this action → Action hotkeys**, then save in the action editor.

**New action…** in a scheduled task creates private URL, program, file/folder, composite or C# script content. The body and timing save together; cancellation leaves no shared action or old group. Scenario templates use the same model.

The Actions toolbar opens **From a template…** and **Public subprograms** directly. Share a sequence of steps across actions and repair its callers when an input or output changes name. Choose **Personal templates** to find saved presets. Use **Find references** on an action or template to locate and edit a linked entry. Linked entries inherit the template’s saved defaults and can restore them after a local override. With **Bring window forward and send keys**, choose an app and record a key or shortcut such as Enter or Ctrl+F. Set the delay before sending keys in milliseconds.

Input sequences now share module editing, saved actions and notification buttons; see [Input sequence](docs/USAGE.md#input-sequence).
