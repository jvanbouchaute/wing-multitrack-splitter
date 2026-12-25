using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace WingMultitrackSplitter
{
    internal static class Program
    {
        private sealed class CliArgs
        {
            public string Action = "split"; // split, info, install, uninstall, help
            public string InputPath;
            public string OutputPath;
            public string SnapPath;
            public string LinkPath;
            public string Prefix;
            public int BitDepth = 24;
            public bool SkipSilent = false;
            public double? SilenceThresholdDb = null;
            public bool AutoSnap = true;
            public bool ExportMarkers = true;
            public bool PrependNumbers = true;
            public bool Overwrite = false;
            public bool PickOutput = false;
            public bool ExplorerMode = false;
            public bool OpenExplorerAfter = false;
        }

        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                Console.OutputEncoding = Encoding.UTF8;
            }
            catch
            {
            }

            CliArgs cli;
            try
            {
                cli = ParseArgs(args);
            }
            catch (Exception ex)
            {
                WriteColoredLine(ConsoleColor.Red, "Error: " + ex.Message);
                Console.WriteLine("Run 'wing-split --help' for usage information.");
                return 2;
            }

            try
            {
                switch (cli.Action)
                {
                    case "help":
                        PrintHelp();
                        return 0;

                    case "version":
                        Console.WriteLine("wing-split v" + AppBuildVersion.Version);
                        return 0;

                    case "install":
                        return RunInstall();

                    case "uninstall":
                        return RunUninstall();

                    case "info":
                        return RunInfo(cli);

                    default:
                        return RunSplit(cli);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine();
                WriteColoredLine(ConsoleColor.Red, "ERROR: " + ex.Message);
                if (cli.ExplorerMode)
                {
                    PauseForExplorer();
                }
                return 1;
            }
        }

        private static int RunInstall()
        {
            PrintBanner();
            ExplorerContextMenu.Install(true);
            WriteColoredLine(ConsoleColor.Green, "[OK] Installed Windows Explorer right-click menu entries:");
            Console.WriteLine("     1. Split WING Session to WAV Tracks...          (exports all channels -> folder picker)");
            Console.WriteLine("     2. Split WING Session (Skip Silent Channels)... (skips unused 0-level tracks -> folder picker)");
            Console.WriteLine();
            WriteColoredLine(ConsoleColor.Green, "[OK] Added wing-split directory to your User PATH.");
            Console.WriteLine("     Executable: " + ExplorerContextMenu.GetExecutablePath());
            Console.WriteLine();
            WriteColoredLine(ConsoleColor.Cyan, "Tip (Windows 11): Hold Shift + Right-Click on any WING session folder (or right-click -> 'Show more options')");
            WriteColoredLine(ConsoleColor.Cyan, "to access the context menu immediately in 1 click.");
            return 0;
        }

        private static int RunUninstall()
        {
            PrintBanner();
            ExplorerContextMenu.Uninstall(true);
            WriteColoredLine(ConsoleColor.Green, "[OK] Removed WING Multitrack Splitter from Windows Explorer context menu and User PATH.");
            return 0;
        }

        private static int RunInfo(CliArgs cli)
        {
            if (string.IsNullOrWhiteSpace(cli.InputPath))
                throw new ArgumentException("Please specify a WING session folder or WAV file.");

            PrintBanner();

            List<WingSession> multiple = WingSession.DiscoverChildSessions(cli.InputPath);
            if (multiple.Count > 0)
            {
                WriteColoredLine(ConsoleColor.Cyan, string.Format("Found {0} WING-LIVE session(s) in {1}:", multiple.Count, cli.InputPath));
                Console.WriteLine();
                for (int i = 0; i < multiple.Count; i++)
                {
                    WingSession s = multiple[i];
                    Console.WriteLine(string.Format("  [{0}] {1,-18} | {2} | {3,2} ch @ {4} Hz | {5} takes | {6} | {7} markers",
                        i + 1,
                        s.DisplayName,
                        s.RecordedTimestamp.HasValue ? s.RecordedTimestamp.Value.ToString("yyyy-MM-dd HH:mm:ss") : "Unknown date       ",
                        s.Channels,
                        s.SampleRate,
                        s.Takes.Count,
                        WavSplitter.FormatTimecode(s.DurationSeconds),
                        s.Markers.Count));
                }
                return 0;
            }

            WingSession session = WingSession.Open(cli.InputPath);
            string snapFile = ResolveEffectiveSnapPath(cli, session);
            string[] names = LoadTrackNamesIfAvailable(snapFile, session.Channels, 0);

            PrintSessionSummary(session, null, snapFile, names);
            if (names != null && names.Length > 0)
            {
                Console.WriteLine();
                WriteColoredLine(ConsoleColor.Cyan, "  Resolved Export Track Filenames:");
                int half = (names.Length + 1) / 2;
                for (int r = 0; r < half; r++)
                {
                    string leftLabel = string.IsNullOrWhiteSpace(names[r])
                        ? string.Format(CultureInfo.InvariantCulture, "Track{0:D2}", r + 1)
                        : WavSplitter.SanitizeFileStem(names[r]);
                    string leftCol = string.Format(CultureInfo.InvariantCulture, "    {0:D2}_{1}.wav", r + 1, leftLabel);

                    int r2 = r + half;
                    if (r2 < names.Length)
                    {
                        string rightLabel = string.IsNullOrWhiteSpace(names[r2])
                            ? string.Format(CultureInfo.InvariantCulture, "Track{0:D2}", r2 + 1)
                            : WavSplitter.SanitizeFileStem(names[r2]);
                        string rightCol = string.Format(CultureInfo.InvariantCulture, "{0:D2}_{1}.wav", r2 + 1, rightLabel);
                        Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0,-34} {1}", leftCol, rightCol));
                    }
                    else
                    {
                        Console.WriteLine(leftCol);
                    }
                }
            }
            return 0;
        }

        private static int RunSplit(CliArgs cli)
        {
            if (string.IsNullOrWhiteSpace(cli.InputPath))
            {
                PrintHelp();
                return 0;
            }

            if (cli.ExplorerMode)
            {
                try { Console.Title = "WING Multitrack Splitter"; } catch { }
            }

            PrintBanner();

            // Check if the user right-clicked an X_LIVE container / SD card root with multiple sessions
            List<WingSession> discovered = WingSession.DiscoverChildSessions(cli.InputPath);
            List<WingSession> sessionsToProcess = new List<WingSession>();

            if (discovered.Count > 1)
            {
                if (!cli.ExplorerMode && !cli.PickOutput)
                {
                    throw new InvalidOperationException(
                        string.Format("'{0}' contains {1} session folders. Specify one session folder, or run 'wing-split info \"{0}\"' to list them.",
                            cli.InputPath, discovered.Count));
                }

                WriteColoredLine(ConsoleColor.Cyan, string.Format("Found {0} WING-LIVE sessions in {1}:", discovered.Count, cli.InputPath));
                Console.WriteLine();
                for (int i = 0; i < discovered.Count; i++)
                {
                    WingSession s = discovered[i];
                    Console.WriteLine(string.Format("  [{0,2}] {1,-18} | {2} | {3,2} ch | {4} | {5} takes",
                        i + 1,
                        s.DisplayName,
                        s.RecordedTimestamp.HasValue ? s.RecordedTimestamp.Value.ToString("yyyy-MM-dd HH:mm:ss") : "Unknown date       ",
                        s.Channels,
                        WavSplitter.FormatTimecode(s.DurationSeconds),
                        s.Takes.Count));
                }
                Console.WriteLine("  [ A] Export ALL sessions (each into its own subfolder)");
                Console.WriteLine();
                Console.Write("Select session number (1-" + discovered.Count + ") or A [default=" + discovered.Count + " latest]: ");
                string choice = (Console.ReadLine() ?? "").Trim();
                Console.WriteLine();

                if (string.Equals(choice, "A", StringComparison.OrdinalIgnoreCase))
                {
                    sessionsToProcess.AddRange(discovered);
                }
                else if (string.IsNullOrEmpty(choice))
                {
                    sessionsToProcess.Add(discovered[discovered.Count - 1]);
                }
                else
                {
                    int idx;
                    if (!int.TryParse(choice, out idx) || idx < 1 || idx > discovered.Count)
                        throw new ArgumentException("Invalid session selection: " + choice);
                    sessionsToProcess.Add(discovered[idx - 1]);
                }
            }
            else if (discovered.Count == 1)
            {
                sessionsToProcess.Add(discovered[0]);
            }
            else
            {
                sessionsToProcess.Add(WingSession.Open(cli.InputPath));
            }

            WingSession linkedSecondary = null;
            if (!string.IsNullOrWhiteSpace(cli.LinkPath))
            {
                linkedSecondary = WingSession.Open(cli.LinkPath);
            }

            // Show session details BEFORE opening the folder picker so the user sees what they are exporting
            WingSession firstSession = sessionsToProcess[0];
            string previewSnap = ResolveEffectiveSnapPath(cli, firstSession);
            int totalPreviewCh = firstSession.Channels + (linkedSecondary != null ? linkedSecondary.Channels : 0);
            string[] previewNames = LoadTrackNamesForSessionPair(previewSnap, firstSession, linkedSecondary);

            if (sessionsToProcess.Count == 1)
            {
                PrintSessionSummary(firstSession, linkedSecondary, previewSnap, previewNames);
            }

            // Determine output folder (Folder Picker dialog if --explorer or --pick-output, else CLI -o or default)
            bool useSessionSubfolder = cli.PickOutput || cli.ExplorerMode || sessionsToProcess.Count > 1;
            string baseOutputDir = cli.OutputPath;
            if (cli.PickOutput || cli.ExplorerMode)
            {
                WriteColoredLine(ConsoleColor.Yellow, "Waiting for destination folder selection...");
                string defaultDir = SuggestDefaultPickerDirectory(firstSession.SessionDirectory);
                string firstSubfolder = GetSessionSubfolderName(firstSession, sessionsToProcess);
                string dialogTitle = sessionsToProcess.Count == 1
                    ? string.Format("Select Parent Folder (will create '{0}' - {1} ch)", firstSubfolder, totalPreviewCh)
                    : string.Format("Select Parent Folder for {0} WING Sessions", sessionsToProcess.Count);

                baseOutputDir = FolderPicker.PickDestinationFolder(dialogTitle, defaultDir);
                if (string.IsNullOrWhiteSpace(baseOutputDir))
                {
                    WriteColoredLine(ConsoleColor.DarkYellow, "Export cancelled by user.");
                    return 0;
                }
            }
            else if (string.IsNullOrWhiteSpace(baseOutputDir))
            {
                DirectoryInfo parent = Directory.GetParent(firstSession.SessionDirectory);
                string baseParent = (parent != null && parent.Exists) ? parent.FullName : firstSession.SessionDirectory;
                string safeName = GetSessionSubfolderName(firstSession, sessionsToProcess);
                baseOutputDir = Path.Combine(baseParent, safeName);
            }

            string lastOutDir = baseOutputDir;

            for (int sIdx = 0; sIdx < sessionsToProcess.Count; sIdx++)
            {
                WingSession session = sessionsToProcess[sIdx];
                string snapFile = (sIdx == 0) ? previewSnap : ResolveEffectiveSnapPath(cli, session);
                string[] trackNames = (sIdx == 0)
                    ? previewNames
                    : LoadTrackNamesForSessionPair(snapFile, session, linkedSecondary);

                string subFolder = GetSessionSubfolderName(session, sessionsToProcess);
                string sessionOutDir;
                if (useSessionSubfolder)
                {
                    string pickedLeaf = new DirectoryInfo(baseOutputDir).Name;
                    sessionOutDir = string.Equals(pickedLeaf, subFolder, StringComparison.OrdinalIgnoreCase)
                        ? baseOutputDir
                        : Path.Combine(baseOutputDir, subFolder);
                }
                else
                {
                    sessionOutDir = baseOutputDir;
                }

                if (sessionsToProcess.Count > 1)
                {
                    Console.WriteLine();
                    PrintSessionSummary(session, linkedSecondary, snapFile, trackNames);
                }

                lastOutDir = sessionOutDir;
                Console.WriteLine();
                WriteColoredLine(ConsoleColor.Cyan, "Destination : " + sessionOutDir);
                Console.WriteLine(string.Format("Format      : {0}-bit PCM Mono WAV @ {1} Hz ({2})",
                    cli.BitDepth,
                    session.SampleRate,
                    cli.SkipSilent ? "skipping silent channels" : "exporting all channels"));
                Console.WriteLine();

                SplitOptions splitOpts = new SplitOptions
                {
                    OutputDirectory = sessionOutDir,
                    OutputBitDepth = cli.BitDepth,
                    SkipSilentChannels = cli.SkipSilent,
                    SilenceThresholdDb = cli.SilenceThresholdDb,
                    PrependTrackNumbers = cli.PrependNumbers,
                    FilePrefix = cli.Prefix,
                    ExportMarkers = cli.ExportMarkers,
                    CustomTrackNames = trackNames,
                    LinkedSecondCardSession = linkedSecondary,
                    OverwriteExisting = cli.Overwrite
                };

                int lastBarChars = -1;
                long lastTitleTick = -2000;
                SplitResult result = WavSplitter.Split(session, splitOpts, prog =>
                {
                    RenderProgressBar(prog, ref lastBarChars);
                    if (cli.ExplorerMode)
                    {
                        long elapsedMs = (long)(prog.ElapsedSeconds * 1000.0);
                        if (elapsedMs - lastTitleTick >= 1000 || prog.Fraction >= 1.0)
                        {
                            lastTitleTick = elapsedMs;
                            try
                            {
                                Console.Title = prog.Fraction >= 1.0
                                    ? "WING Splitter - 100% Done - " + session.DisplayName
                                    : string.Format(CultureInfo.InvariantCulture,
                                        "WING Splitter - {0:F0}% (ETA {1}) - {2}",
                                        prog.Fraction * 100.0,
                                        FormatEta(prog.EstimatedRemainingSeconds),
                                        session.DisplayName);
                            }
                            catch
                            {
                            }
                        }
                    }
                });

                Console.WriteLine();
                Console.WriteLine();
                WriteColoredLine(ConsoleColor.Green, string.Format(CultureInfo.InvariantCulture,
                    "[DONE] Exported {0} synchronized WAV track(s) in {1:F2}s ({2} frames / {3} per track).",
                    result.ExportedTracks.Count,
                    result.Elapsed.TotalSeconds,
                    result.FramesExported.ToString("N0", CultureInfo.InvariantCulture),
                    WavSplitter.FormatTimecode((double)result.FramesExported / result.SampleRate)));

                if (result.SkippedSilentTracks.Count > 0)
                {
                    WriteColoredLine(ConsoleColor.DarkGray, string.Format(
                        "       Skipped {0} silent channel(s).", result.SkippedSilentTracks.Count));
                }

                if (!string.IsNullOrEmpty(result.MarkersCsvPath))
                {
                    WriteColoredLine(ConsoleColor.Green, string.Format(
                        "       Embedded {0} marker(s) as WAV cues + wrote {1}",
                        session.Markers.Count,
                        Path.GetFileName(result.MarkersCsvPath)));
                }
            }

            if (cli.ExplorerMode || cli.OpenExplorerAfter)
            {
                TryOpenFolderInExplorer(lastOutDir);
            }

            if (cli.ExplorerMode)
            {
                PauseForExplorer();
            }

            return 0;
        }

        private static void RenderProgressBar(SplitProgress p, ref int lastLineLen)
        {
            const int barWidth = 24;
            double frac = Math.Max(0.0, Math.Min(1.0, p.Fraction));
            int filled = (int)Math.Round(frac * barWidth);
            string bar = new string('#', filled) + new string('-', barWidth - filled);
            string etaText = FormatEta(p.EstimatedRemainingSeconds);
            string line = string.Format(CultureInfo.InvariantCulture,
                "\r  [{0}] {1,5:F1}% | Take {2}/{3} | {4,5:F1} MB/s | ETA {5}",
                bar,
                frac * 100.0,
                p.CurrentTakeIndex,
                p.TotalTakes,
                p.ThroughputMBps,
                etaText);

            if (line.Length < lastLineLen)
            {
                line += new string(' ', lastLineLen - line.Length);
            }
            lastLineLen = line.Length;
            Console.Write(line);
        }

        private static string FormatEta(double? remainingSeconds)
        {
            if (!remainingSeconds.HasValue || double.IsNaN(remainingSeconds.Value) || double.IsInfinity(remainingSeconds.Value))
            {
                return "--:--";
            }

            int totalSec = (int)Math.Ceiling(Math.Max(0.0, remainingSeconds.Value));
            int hours = totalSec / 3600;
            int mins = (totalSec % 3600) / 60;
            int secs = totalSec % 60;

            if (hours > 0)
            {
                return string.Format(CultureInfo.InvariantCulture, "{0}:{1:D2}:{2:D2}", hours, mins, secs);
            }
            return string.Format(CultureInfo.InvariantCulture, "{0:D2}:{1:D2}", mins, secs);
        }

        private static void PrintSessionSummary(
            WingSession session,
            WingSession linkedSecondary,
            string snapFile,
            string[] trackNames)
        {
            int totalCh = session.Channels + (linkedSecondary != null ? linkedSecondary.Channels : 0);
            double totalGiB = (session.TotalSourceBytes + (linkedSecondary != null ? linkedSecondary.TotalSourceBytes : 0)) / (1024.0 * 1024.0 * 1024.0);

            Console.WriteLine("  Session     : " + session.DisplayName +
                (session.DisplayName != session.FolderName ? " (" + session.FolderName + ")" : ""));
            Console.WriteLine("  Source Path : " + session.SessionDirectory);
            if (linkedSecondary != null)
            {
                Console.WriteLine("  Linked SD2  : " + linkedSecondary.SessionDirectory);
            }
            if (session.RecordedTimestamp.HasValue)
            {
                Console.WriteLine("  Recorded    : " + session.RecordedTimestamp.Value.ToString("yyyy-MM-dd HH:mm:ss"));
            }
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "  Audio Specs : {0} channels @ {1} Hz ({2}-bit source, {3} take file(s), {4:F2} GiB)",
                totalCh,
                session.SampleRate,
                session.SourceBitsPerSample,
                session.Takes.Count,
                totalGiB));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "  Duration    : {0} ({1} sample frames)",
                WavSplitter.FormatTimecode(session.DurationSeconds),
                session.TotalFrames.ToString("N0", CultureInfo.InvariantCulture)));
            Console.WriteLine("  Markers     : " + (session.Markers.Count > 0
                ? session.Markers.Count + " live marker(s) in SE_LOG.BIN"
                : "None"));

            if (!string.IsNullOrEmpty(snapFile))
            {
                int namedCount = 0;
                if (trackNames != null)
                {
                    foreach (string n in trackNames)
                    {
                        if (!string.IsNullOrWhiteSpace(n)) namedCount++;
                    }
                }
                WriteColoredLine(namedCount > 0 ? ConsoleColor.Green : ConsoleColor.Yellow, string.Format(
                    "  WING .snap  : {0} ({1}/{2} track names resolved)",
                    Path.GetFileName(snapFile), namedCount, totalCh));
            }
            else
            {
                Console.WriteLine("  WING .snap  : None found (using default Track01..Track" + totalCh.ToString("D2") + " names)");
            }
        }

        private static string GetSessionSubfolderName(WingSession session, List<WingSession> allSessions)
        {
            string baseName = WavSplitter.SanitizeFileStem(session.DisplayName);
            if (string.IsNullOrEmpty(baseName))
            {
                baseName = WavSplitter.SanitizeFileStem(session.FolderName);
            }
            if (string.IsNullOrEmpty(baseName))
            {
                baseName = "WING_Session";
            }

            if (allSessions != null && allSessions.Count > 1)
            {
                int sameNameCount = 0;
                foreach (WingSession other in allSessions)
                {
                    string otherName = WavSplitter.SanitizeFileStem(other.DisplayName);
                    if (string.IsNullOrEmpty(otherName))
                        otherName = WavSplitter.SanitizeFileStem(other.FolderName);
                    if (string.Equals(baseName, otherName, StringComparison.OrdinalIgnoreCase))
                        sameNameCount++;
                }

                if (sameNameCount > 1 && !string.Equals(baseName, session.FolderName, StringComparison.OrdinalIgnoreCase))
                {
                    string folderTag = WavSplitter.SanitizeFileStem(session.FolderName);
                    if (!string.IsNullOrEmpty(folderTag))
                        return baseName + "_" + folderTag;
                }
            }

            return baseName;
        }

        private static string ResolveEffectiveSnapPath(CliArgs cli, WingSession session)
        {
            if (!string.IsNullOrWhiteSpace(cli.SnapPath))
            {
                if (!File.Exists(cli.SnapPath))
                    throw new FileNotFoundException("Specified WING .snap file does not exist: " + cli.SnapPath);
                return Path.GetFullPath(cli.SnapPath);
            }
            if (!cli.AutoSnap)
                return null;

            string corruptSkipped;
            string found = WingSnapParser.DiscoverSnapFile(session.SessionDirectory, session.RecordedTimestamp, out corruptSkipped);
            if (!string.IsNullOrEmpty(corruptSkipped))
            {
                if (!string.IsNullOrEmpty(found))
                {
                    WriteColoredLine(ConsoleColor.Yellow, string.Format(
                        "  Warning: Corrupted non-JSON .snap skipped ({0}); using valid fallback: {1}",
                        corruptSkipped, found));
                }
                else
                {
                    WriteColoredLine(ConsoleColor.Yellow, string.Format(
                        "  Warning: Corrupted non-JSON .snap ignored ({0}) — re-copy it from WingEdit and safely eject the SD card.",
                        corruptSkipped));
                }
            }
            return found;
        }

        private static string[] LoadTrackNamesForSessionPair(string snapFile, WingSession primary, WingSession secondary)
        {
            if (string.IsNullOrEmpty(snapFile))
                return null;

            string[] primaryNames = LoadTrackNamesIfAvailable(snapFile, primary.Channels, 0);
            if (secondary == null)
                return primaryNames;

            string[] secondaryNames = LoadTrackNamesIfAvailable(snapFile, secondary.Channels, 32);
            string[] combined = new string[primary.Channels + secondary.Channels];
            if (primaryNames != null)
                Array.Copy(primaryNames, 0, combined, 0, primary.Channels);
            if (secondaryNames != null)
                Array.Copy(secondaryNames, 0, combined, primary.Channels, secondary.Channels);
            return combined;
        }

        private static string[] LoadTrackNamesIfAvailable(string snapFile, int channels, int slotOffset)
        {
            if (string.IsNullOrEmpty(snapFile))
                return null;
            try
            {
                return WingSnapParser.ResolveTrackNames(snapFile, channels, slotOffset);
            }
            catch (Exception ex)
            {
                WriteColoredLine(ConsoleColor.Yellow, "  Warning: Could not parse .snap file (" + ex.Message + "). Using default track names.");
                return null;
            }
        }

        private static string SuggestDefaultPickerDirectory(string sessionDir)
        {
            try
            {
                string root = Path.GetPathRoot(sessionDir);
                if (!string.IsNullOrEmpty(root))
                {
                    DriveInfo di = new DriveInfo(root);
                    // If right-clicking directly on a removable SD card, default picker to Music or Documents on local PC
                    if (di.DriveType == DriveType.Removable)
                    {
                        string music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
                        if (!string.IsNullOrEmpty(music) && Directory.Exists(music))
                            return music;
                        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                        if (!string.IsNullOrEmpty(docs) && Directory.Exists(docs))
                            return docs;
                    }
                }

                DirectoryInfo parent = Directory.GetParent(sessionDir);
                if (parent != null && parent.Exists)
                    return parent.FullName;
            }
            catch
            {
            }
            return sessionDir;
        }

        private static void TryOpenFolderInExplorer(string folderPath)
        {
            try
            {
                if (!string.IsNullOrEmpty(folderPath) && Directory.Exists(folderPath))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = "\"" + folderPath + "\"",
                        UseShellExecute = true
                    });
                }
            }
            catch
            {
            }
        }

        private static void PauseForExplorer()
        {
            Console.WriteLine();
            Console.Write("Press any key to close this window...");
            try
            {
                Console.ReadKey(true);
            }
            catch
            {
            }
        }

        private static CliArgs ParseArgs(string[] args)
        {
            CliArgs res = new CliArgs();
            if (args == null || args.Length == 0)
            {
                res.Action = "help";
                return res;
            }

            List<string> positional = new List<string>();

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.IsNullOrEmpty(a)) continue;

                switch (a.ToLowerInvariant())
                {
                    case "-h":
                    case "--help":
                    case "/?":
                    case "help":
                        res.Action = "help";
                        return res;

                    case "-v":
                    case "--version":
                    case "version":
                        res.Action = "version";
                        return res;

                    case "install":
                    case "install-menu":
                    case "--install":
                    case "--install-menu":
                        res.Action = "install";
                        break;

                    case "uninstall":
                    case "uninstall-menu":
                    case "--uninstall":
                    case "--uninstall-menu":
                        res.Action = "uninstall";
                        break;

                    case "info":
                    case "--info":
                        res.Action = "info";
                        break;

                    case "-o":
                    case "--output":
                        res.OutputPath = RequireNextArg(args, ref i, a);
                        break;

                    case "-b":
                    case "--bits":
                        string bitsStr = RequireNextArg(args, ref i, a);
                        int bits;
                        if (!int.TryParse(bitsStr, out bits) || (bits != 16 && bits != 24 && bits != 32))
                            throw new ArgumentException("Invalid bit depth '" + bitsStr + "'. Choose 16, 24, or 32.");
                        res.BitDepth = bits;
                        break;

                    case "-s":
                    case "--snap":
                        res.SnapPath = RequireNextArg(args, ref i, a);
                        break;

                    case "--no-snap":
                        res.AutoSnap = false;
                        break;

                    case "--link":
                        res.LinkPath = RequireNextArg(args, ref i, a);
                        break;

                    case "--prefix":
                        res.Prefix = RequireNextArg(args, ref i, a);
                        break;

                    case "--no-number-prefix":
                        res.PrependNumbers = false;
                        break;

                    case "--skip-silent":
                        res.SkipSilent = true;
                        break;

                    case "--silence-db":
                        string dbStr = RequireNextArg(args, ref i, a);
                        double db;
                        if (!double.TryParse(dbStr, NumberStyles.Float, CultureInfo.InvariantCulture, out db))
                            throw new ArgumentException("Invalid dBFS value for --silence-db: " + dbStr);
                        res.SkipSilent = true;
                        res.SilenceThresholdDb = db;
                        break;

                    case "--no-markers":
                        res.ExportMarkers = false;
                        break;

                    case "--overwrite":
                        res.Overwrite = true;
                        break;

                    case "--pick-output":
                        res.PickOutput = true;
                        break;

                    case "--explorer":
                        res.ExplorerMode = true;
                        res.PickOutput = true;
                        break;

                    case "--open":
                        res.OpenExplorerAfter = true;
                        break;

                    default:
                        if (a.StartsWith("-", StringComparison.Ordinal))
                            throw new ArgumentException("Unknown option: " + a);
                        positional.Add(a);
                        break;
                }
            }

            if (positional.Count > 0)
            {
                res.InputPath = positional[0];
            }
            if (positional.Count > 1 && string.IsNullOrEmpty(res.OutputPath))
            {
                res.OutputPath = positional[1];
            }

            return res;
        }

        private static string RequireNextArg(string[] args, ref int index, string flag)
        {
            if (index + 1 >= args.Length)
                throw new ArgumentException("Missing value after " + flag);
            index++;
            return args[index];
        }

        private static void PrintBanner()
        {
            WriteColoredLine(ConsoleColor.Cyan, "==================================================================");
            WriteColoredLine(ConsoleColor.Cyan, "  Behringer WING / WING Rack Multitrack Session Splitter v" + AppBuildVersion.Version);
            WriteColoredLine(ConsoleColor.Cyan, "==================================================================");
        }

        private static void PrintHelp()
        {
            PrintBanner();
            Console.WriteLine();
            Console.WriteLine("Splits Behringer WING-LIVE (and X-Live) SD card multitrack sessions into");
            Console.WriteLine("sample-synchronized mono WAV stems ready for direct DAW import.");
            Console.WriteLine("Automatically stitches 4 GB FAT32 split files (00000001.WAV, 00000002.WAV, ...),");
            Console.WriteLine("names tracks from WING .snap files, and embeds BWF timecode + live markers.");
            Console.WriteLine();
            Console.WriteLine("USAGE:");
            Console.WriteLine("  wing-split <session_folder_or_file> [options]");
            Console.WriteLine("  wing-split info <session_folder_or_X_LIVE_dir>");
            Console.WriteLine("  wing-split install       Register Windows Explorer right-click menu & User PATH");
            Console.WriteLine("  wing-split uninstall     Remove Windows Explorer right-click menu & User PATH");
            Console.WriteLine();
            Console.WriteLine("OPTIONS:");
            Console.WriteLine("  -o, --output <dir>       Destination directory for split WAV tracks");
            Console.WriteLine("  --pick-output            Open Windows folder picker dialog to choose destination");
            Console.WriteLine("  -b, --bits <16|24|32>    Output PCM bit depth (default: 24 — lossless WING audio)");
            Console.WriteLine("  --skip-silent            Skip unused/pure-silent channels (default: export all)");
            Console.WriteLine("  --silence-db <dBFS>      Treat tracks peaking below threshold (e.g. -90) as silent");
            Console.WriteLine("  -s, --snap <file.snap>   WING .snap file for track names (auto-detected by default)");
            Console.WriteLine("  --no-snap                Disable automatic WING .snap discovery");
            Console.WriteLine("  --no-markers             Do not embed WAV cue markers or write markers.csv");
            Console.WriteLine("  --link <sd2_folder>      Link second WING-LIVE SD card session (tracks 33-64)");
            Console.WriteLine("  --prefix <text>          Prepend text prefix to every track filename");
            Console.WriteLine("  --no-number-prefix       Omit 01_, 02_ channel number prefixes");
            Console.WriteLine("  --overwrite              Overwrite existing WAV files instead of renaming (2)");
            Console.WriteLine("  --open                   Open destination folder in Explorer when complete");
            Console.WriteLine("  -v, --version            Show version number");
            Console.WriteLine("  -h, --help               Show this help message");
            Console.WriteLine();
            Console.WriteLine("EXAMPLES:");
            Console.WriteLine("  wing-split \"E:\\X_LIVE\\5C7D85F1\" -o \"D:\\DAW\\FridayGig\\Stems\"");
            Console.WriteLine("  wing-split \"E:\\X_LIVE\\5C7D85F1\" --pick-output --skip-silent");
            Console.WriteLine("  wing-split \"D:\\Show\\5C7D85F1\" --snap \"D:\\Show\\BandSetup.snap\" -o \"D:\\Show\\WAVs\"");
            Console.WriteLine("  wing-split install");
        }

        private static void WriteColoredLine(ConsoleColor color, string text)
        {
            ConsoleColor prev = Console.ForegroundColor;
            try
            {
                Console.ForegroundColor = color;
                Console.WriteLine(text);
            }
            finally
            {
                Console.ForegroundColor = prev;
            }
        }
    }
}
