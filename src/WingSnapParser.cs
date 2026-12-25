using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace WingMultitrackSplitter
{
    public static class WingSnapParser
    {
        /// <summary>
        /// Auto-discover a valid JSON Behringer WING .snap file in the session folder, parent folder,
        /// SD card root, or (if an SD card copy was corrupted during unsafe removal) WingEdit's local Library.
        /// </summary>
        public static string DiscoverSnapFile(string sessionDir, DateTime? sessionTimestamp)
        {
            string ignored;
            return DiscoverSnapFile(sessionDir, sessionTimestamp, out ignored);
        }

        public static string DiscoverSnapFile(string sessionDir, DateTime? sessionTimestamp, out string corruptSkippedPath)
        {
            corruptSkippedPath = null;
            if (string.IsNullOrEmpty(sessionDir) || !Directory.Exists(sessionDir))
                return null;

            string firstCorrupt = null;
            string best = PickBestSnapInDir(sessionDir, sessionTimestamp, ref firstCorrupt);
            if (best != null)
            {
                corruptSkippedPath = firstCorrupt;
                return best;
            }

            DirectoryInfo parent = Directory.GetParent(sessionDir);
            if (parent != null && parent.Exists)
            {
                best = PickBestSnapInDir(parent.FullName, sessionTimestamp, ref firstCorrupt);
                if (best != null)
                {
                    corruptSkippedPath = firstCorrupt;
                    return best;
                }

                // If parent is X_LIVE on an SD card, also check the SD card root if any .snap sits at root
                if (string.Equals(parent.Name, "X_LIVE", StringComparison.OrdinalIgnoreCase) &&
                    parent.Parent != null && parent.Parent.Exists)
                {
                    best = PickBestSnapInDir(parent.Parent.FullName, sessionTimestamp, ref firstCorrupt);
                    if (best != null)
                    {
                        corruptSkippedPath = firstCorrupt;
                        return best;
                    }
                }
            }

            // If a .snap file on the SD card was corrupted (e.g. FAT32 cache not flushed before eject),
            // check Documents\WingEdit for an intact local copy with the exact same filename!
            if (firstCorrupt != null)
            {
                corruptSkippedPath = firstCorrupt;
                string recovered = TryFindMatchingSnapInWingEditLibrary(Path.GetFileName(firstCorrupt));
                if (recovered != null)
                    return recovered;
            }

            return null;
        }

        private static string PickBestSnapInDir(string dir, DateTime? targetTime, ref string firstCorrupt)
        {
            string[] files;
            try
            {
                files = Directory.GetFiles(dir, "*.snap", SearchOption.TopDirectoryOnly);
            }
            catch
            {
                return null;
            }

            if (files == null || files.Length == 0)
                return null;

            List<string> validFiles = new List<string>();
            foreach (string f in files)
            {
                if (IsValidJsonSnapFile(f))
                {
                    validFiles.Add(f);
                }
                else if (firstCorrupt == null)
                {
                    firstCorrupt = f;
                }
            }

            if (validFiles.Count == 0)
                return null;

            if (validFiles.Count == 1)
                return validFiles[0];

            string bestFile = validFiles[0];
            double bestScore = double.MaxValue;
            foreach (string f in validFiles)
            {
                try
                {
                    DateTime wt = File.GetLastWriteTime(f);
                    double diff = targetTime.HasValue
                        ? Math.Abs((wt - targetTime.Value).TotalSeconds)
                        : -wt.Ticks;
                    if (diff < bestScore)
                    {
                        bestScore = diff;
                        bestFile = f;
                    }
                }
                catch
                {
                }
            }
            return bestFile;
        }

        public static bool IsValidJsonSnapFile(string path)
        {
            try
            {
                FileInfo fi = new FileInfo(path);
                if (!fi.Exists || fi.Length < 2 || fi.Length > MaxSnapFileBytes)
                    return false;

                byte[] header = new byte[Math.Min(128, (int)fi.Length)];
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    int read = fs.Read(header, 0, header.Length);
                    int i = 0;
                    // Skip UTF-8 BOM if present
                    if (read >= 3 && header[0] == 0xEF && header[1] == 0xBB && header[2] == 0xBF)
                        i = 3;

                    while (i < read)
                    {
                        byte b = header[i];
                        if (b == (byte)' ' || b == (byte)'\t' || b == (byte)'\r' || b == (byte)'\n')
                        {
                            i++;
                            continue;
                        }
                        return b == (byte)'{';
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        private static string TryFindMatchingSnapInWingEditLibrary(string snapFileName)
        {
            if (string.IsNullOrWhiteSpace(snapFileName))
                return null;

            try
            {
                string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (string.IsNullOrEmpty(docs))
                    return null;

                string wingEditRoot = Path.Combine(docs, "WingEdit");
                if (!Directory.Exists(wingEditRoot))
                    return null;

                string[] matches = Directory.GetFiles(wingEditRoot, snapFileName, SearchOption.AllDirectories);
                foreach (string m in matches)
                {
                    if (IsValidJsonSnapFile(m))
                        return m;
                }
            }
            catch
            {
            }
            return null;
        }

        /// <summary>
        /// Extract 1-based track names (length == channelCount) from a WING .snap JSON file.
        /// cardSlotOffset is 0 for SD1 (channels 1..32) or 32 for SD2 (channels 33..64).
        /// Entries without a resolved name remain null/empty so caller can apply default naming.
        /// </summary>
        private const long MaxSnapFileBytes = 32L * 1024L * 1024L; // 32 MiB guard

        public static string[] ResolveTrackNames(string snapPath, int channelCount, int cardSlotOffset)
        {
            string[] names = new string[channelCount];
            FileInfo fi = new FileInfo(snapPath);
            if (fi.Length > MaxSnapFileBytes)
                throw new InvalidDataException("WING .snap file exceeds 32 MiB safety limit.");

            string json = File.ReadAllText(snapPath, Encoding.UTF8);
            Dictionary<string, object> root = SimpleJson.ParseObject(json);
            if (root == null)
                throw new InvalidDataException("File is not a valid JSON WING snapshot (file may be corrupted — re-save or re-copy from WingEdit and safely eject the SD card).");

            Dictionary<string, object> ae = GetDict(root, "ae_data") ?? root;
            Dictionary<string, object> io = GetDict(ae, "io");
            Dictionary<string, object> ioIn = GetDict(io, "in");
            Dictionary<string, object> ioOut = GetDict(io, "out");
            Dictionary<string, object> crdOut = GetDict(ioOut, "CRD") ?? GetDict(ioOut, "WLIVE");

            Dictionary<string, object> ioInCrd = GetDict(ioIn, "CRD") ?? GetDict(ioIn, "WLIVE");
            bool anyCrdRoutingPresent = (crdOut != null && crdOut.Count > 0)
                || (ioInCrd != null && HasAnyNamedSource(ioInCrd))
                || HasAnyVirtualSoundcheckPatch(ae);

            for (int i = 0; i < channelCount; i++)
            {
                int slot = cardSlotOffset + i + 1; // 1..64
                string resolved = null;
                bool explicitlyOff = false;

                // 1. Direct WING-LIVE Record output patch: ae_data.io.out.CRD.<slot> (Authoritative!)
                if (crdOut != null)
                {
                    Dictionary<string, object> slotNode = GetIndexedNode(crdOut, slot);
                    if (slotNode != null)
                    {
                        string grp = GetString(slotNode, "grp");
                        int srcIdx = GetInt(slotNode, "in", GetInt(slotNode, "idx", 0));
                        if (string.Equals(grp, "OFF", StringComparison.OrdinalIgnoreCase))
                        {
                            explicitlyOff = true;
                        }
                        else if (!string.IsNullOrEmpty(grp) && srcIdx > 0)
                        {
                            resolved = ResolveSignalName(ae, ioIn, grp, srcIdx, 0);
                            // If patched source had no name, also check WLIVE card source label (io.in.CRD.<slot>)
                            if (string.IsNullOrWhiteSpace(resolved))
                            {
                                resolved = GetIoInSourceName(ioIn, "CRD", slot);
                            }
                        }
                    }
                }

                if (!explicitlyOff)
                {
                    // 2. WLIVE card input source label (io.in.CRD.<slot>) when output patch wasn't saved
                    if (string.IsNullOrWhiteSpace(resolved))
                    {
                        resolved = GetIoInSourceName(ioIn, "CRD", slot);
                    }

                    // 3. Virtual soundcheck input patch on ch / aux (altgrp=CRD/WLIVE or grp=CRD/WLIVE)
                    if (string.IsNullOrWhiteSpace(resolved))
                    {
                        resolved = ResolveFromVirtualSoundcheck(ae, ioIn, slot);
                    }

                    // 4. Fallback to sequential channel strip names if no CRD routing was saved in snapshot
                    if (string.IsNullOrWhiteSpace(resolved) && !anyCrdRoutingPresent && slot <= 40)
                    {
                        resolved = ResolveChannelStripName(ae, ioIn, "ch", slot);
                    }
                }

                if (!string.IsNullOrWhiteSpace(resolved))
                {
                    names[i] = resolved.Trim();
                }
            }

            return names;
        }

        private static bool HasAnyNamedSource(Dictionary<string, object> grpDict)
        {
            if (grpDict == null) return false;
            foreach (KeyValuePair<string, object> kv in grpDict)
            {
                Dictionary<string, object> node = kv.Value as Dictionary<string, object>;
                if (!string.IsNullOrWhiteSpace(GetStripDirectName(node)))
                    return true;
            }
            return false;
        }

        private static bool HasAnyVirtualSoundcheckPatch(Dictionary<string, object> ae)
        {
            foreach (string section in new[] { "ch", "aux" })
            {
                Dictionary<string, object> strips = GetDict(ae, section);
                if (strips == null) continue;
                foreach (KeyValuePair<string, object> kv in strips)
                {
                    Dictionary<string, object> strip = kv.Value as Dictionary<string, object>;
                    Dictionary<string, object> conn = GetDict(GetDict(strip, "in"), "conn");
                    if (conn == null) continue;

                    string grp = GetString(conn, "grp");
                    string altGrp = GetString(conn, "altgrp");
                    if (IsCardGroup(grp) || IsCardGroup(altGrp))
                        return true;

                    // Also support nested alt: { grp: "WLIVE", idx: 1 } variant
                    Dictionary<string, object> altObj = GetDict(GetDict(strip, "in"), "alt");
                    if (altObj != null && IsCardGroup(GetString(altObj, "grp")))
                        return true;
                }
            }
            return false;
        }

        private static bool IsCardGroup(string grp)
        {
            return string.Equals(grp, "CRD", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(grp, "WLIVE", StringComparison.OrdinalIgnoreCase);
        }

        private static string ResolveFromVirtualSoundcheck(
            Dictionary<string, object> ae,
            Dictionary<string, object> ioIn,
            int cardSlot)
        {
            foreach (string section in new[] { "ch", "aux" })
            {
                Dictionary<string, object> strips = GetDict(ae, section);
                if (strips == null) continue;

                int max = section == "ch" ? 40 : 8;
                for (int c = 1; c <= max; c++)
                {
                    Dictionary<string, object> strip = GetIndexedNode(strips, c);
                    if (strip == null) continue;

                    Dictionary<string, object> inNode = GetDict(strip, "in");
                    Dictionary<string, object> conn = GetDict(inNode, "conn");
                    bool matches = false;

                    if (conn != null)
                    {
                        string altGrp = GetString(conn, "altgrp");
                        int altIn = GetInt(conn, "altin", GetInt(conn, "altidx", 0));
                        if (IsCardGroup(altGrp) && altIn == cardSlot)
                            matches = true;

                        string mainGrp = GetString(conn, "grp");
                        int mainIn = GetInt(conn, "in", GetInt(conn, "idx", 0));
                        if (IsCardGroup(mainGrp) && mainIn == cardSlot)
                            matches = true;
                    }

                    if (!matches && inNode != null)
                    {
                        Dictionary<string, object> altObj = GetDict(inNode, "alt");
                        if (altObj != null &&
                            IsCardGroup(GetString(altObj, "grp")) &&
                            GetInt(altObj, "in", GetInt(altObj, "idx", 0)) == cardSlot)
                        {
                            matches = true;
                        }
                    }

                    if (matches)
                    {
                        // Only read strip's own "name" when clink is NOT true; when clink==true, WING ignores strip.name and inherits from Source!
                        if (!IsExplicitlyClinked(strip))
                        {
                            string name = GetStripDirectName(strip);
                            if (!string.IsNullOrWhiteSpace(name))
                                return name;
                        }

                        // Inherit name from primary source (when primary isn't CRD)
                        if (conn != null)
                        {
                            string pGrp = GetString(conn, "grp");
                            int pIn = GetInt(conn, "in", GetInt(conn, "idx", 0));
                            if (!string.IsNullOrEmpty(pGrp) && !IsCardGroup(pGrp) && pIn > 0)
                            {
                                string srcName = GetIoInSourceName(ioIn, pGrp, pIn);
                                if (!string.IsNullOrWhiteSpace(srcName))
                                    return srcName;
                            }
                        }
                    }
                }
            }
            return null;
        }

        private static string ResolveSignalName(
            Dictionary<string, object> ae,
            Dictionary<string, object> ioIn,
            string grp,
            int idx,
            int depth)
        {
            if (depth > 4 || string.IsNullOrEmpty(grp) || idx <= 0)
                return null;

            string upper = grp.ToUpperInvariant().TrimStart('$');

            // User Signal / Patch (USR 1..48)
            if (upper == "USR")
            {
                Dictionary<string, object> usrGroup = GetDict(ioIn, "USR");
                Dictionary<string, object> usrNode = GetIndexedNode(usrGroup, idx);
                if (usrNode != null)
                {
                    string usrName = GetIoInSourceName(ioIn, "USR", idx);
                    if (!string.IsNullOrWhiteSpace(usrName))
                        return usrName;

                    Dictionary<string, object> userTap = GetDict(usrNode, "user");
                    if (userTap != null)
                    {
                        string tapGrp = GetString(userTap, "grp");
                        int tapIn = GetInt(userTap, "in", GetInt(userTap, "idx", 0));
                        if (!string.IsNullOrEmpty(tapGrp) && tapIn > 0)
                        {
                            return ResolveSignalName(ae, ioIn, tapGrp, tapIn, depth + 1);
                        }
                    }
                }
                return null;
            }

            // Direct channel reference (e.g. from USR signal tap: grp="CH", in=1..40)
            if (upper == "CH" || upper == "IN")
            {
                return ResolveChannelStripName(ae, ioIn, "ch", idx);
            }

            // Bus / Main / Matrix (1..32 -> 16 stereo buses, 1..8 -> 4 stereo mains, 1..16 -> 8 stereo matrices)
            if (upper == "BUS")
            {
                return ResolveStereoBusFamilyName(ae, ioIn, "bus", "$BUS", idx, 16);
            }
            if (upper == "MAIN")
            {
                return ResolveStereoBusFamilyName(ae, ioIn, "main", "$MAIN", idx, 4);
            }
            if (upper == "MTX")
            {
                return ResolveStereoBusFamilyName(ae, ioIn, "mtx", "$MTX", idx, 8);
            }
            if (upper == "SEND" || upper == "MON")
            {
                string ioName = GetIoInSourceName(ioIn, "$" + upper, idx) ?? GetIoInSourceName(ioIn, upper, idx);
                if (!string.IsNullOrWhiteSpace(ioName))
                    return ioName;
            }

            // Physical / digital input source groups: LCL, AUX, A, B, C, SC, USB, CRD, MOD, PLAY, AES, OSC
            // 1. The Source itself (io.in.<GRP>.<idx>) is authoritative when patched directly to WLIVE REC!
            string sourceName = GetIoInSourceName(ioIn, upper, idx);
            if (!string.IsNullOrWhiteSpace(sourceName))
                return sourceName;

            // 2. Only if the Source itself was left unnamed, check if an unlinked (clink=false) channel strip names it
            string stripCustom = FindChannelPatchedToSource(ae, upper, idx);
            if (!string.IsNullOrWhiteSpace(stripCustom))
                return stripCustom;

            // 3. If grp=="AUX" and no io.in.AUX name was set, also check aux.<idx>
            if (upper == "AUX")
            {
                string auxStripName = ResolveChannelStripName(ae, ioIn, "aux", idx);
                if (!string.IsNullOrWhiteSpace(auxStripName))
                    return auxStripName;
            }

            return null;
        }

        private static string ResolveStereoBusFamilyName(
            Dictionary<string, object> ae,
            Dictionary<string, object> ioIn,
            string aeSection,
            string ioInSection,
            int tapIndex,
            int maxBuses)
        {
            // First check io.in.$BUS.<tapIndex>.name if present
            string ioName = GetIoInSourceName(ioIn, ioInSection, tapIndex);
            if (!string.IsNullOrWhiteSpace(ioName))
                return ioName;

            int busNum = (tapIndex + 1) / 2;
            string side = (tapIndex % 2 == 1) ? "L" : "R";
            if (busNum >= 1 && busNum <= maxBuses)
            {
                Dictionary<string, object> sectionDict = GetDict(ae, aeSection);
                Dictionary<string, object> busNode = GetIndexedNode(sectionDict, busNum);
                string baseName = GetStripDirectName(busNode);
                if (string.IsNullOrWhiteSpace(baseName))
                {
                    baseName = string.Format("{0}{1}", aeSection.ToUpperInvariant(), busNum);
                }
                return string.Format("{0}_{1}", baseName.Trim(), side);
            }
            return null;
        }

        private static string ResolveChannelStripName(
            Dictionary<string, object> ae,
            Dictionary<string, object> ioIn,
            string section,
            int index)
        {
            Dictionary<string, object> strips = GetDict(ae, section);
            Dictionary<string, object> strip = GetIndexedNode(strips, index);
            if (strip == null)
                return null;

            // Only trust strip["name"] when clink is NOT explicitly true!
            if (!IsExplicitlyClinked(strip))
            {
                string direct = GetStripDirectName(strip);
                if (!string.IsNullOrWhiteSpace(direct))
                    return direct;
            }

            Dictionary<string, object> conn = GetDict(GetDict(strip, "in"), "conn");
            if (conn != null)
            {
                string grp = GetString(conn, "grp");
                int srcIdx = GetInt(conn, "in", GetInt(conn, "idx", 0));
                if (!string.IsNullOrEmpty(grp) && srcIdx > 0 && !IsCardGroup(grp))
                {
                    return GetIoInSourceName(ioIn, grp, srcIdx);
                }
            }
            return null;
        }

        private static string FindChannelPatchedToSource(Dictionary<string, object> ae, string grp, int srcIdx)
        {
            foreach (string section in new[] { "ch", "aux" })
            {
                Dictionary<string, object> strips = GetDict(ae, section);
                if (strips == null) continue;
                int max = section == "ch" ? 40 : 8;
                for (int c = 1; c <= max; c++)
                {
                    Dictionary<string, object> strip = GetIndexedNode(strips, c);
                    if (strip == null) continue;

                    // When clink == true, strip["name"] is dormant/stale and ignored by WING firmware
                    if (IsExplicitlyClinked(strip))
                        continue;

                    Dictionary<string, object> conn = GetDict(GetDict(strip, "in"), "conn");
                    if (conn == null) continue;

                    string cGrp = GetString(conn, "grp");
                    int cIn = GetInt(conn, "in", GetInt(conn, "idx", 0));
                    if (string.Equals(cGrp, grp, StringComparison.OrdinalIgnoreCase) && cIn == srcIdx)
                    {
                        string name = GetStripDirectName(strip);
                        if (!string.IsNullOrWhiteSpace(name))
                            return name;
                    }
                }
            }
            return null;
        }

        private static bool IsExplicitlyClinked(Dictionary<string, object> strip)
        {
            if (strip == null) return false;
            object v;
            if (!strip.TryGetValue("clink", out v) || v == null)
                return false;
            if (v is bool) return (bool)v;
            string s = Convert.ToString(v, CultureInfo.InvariantCulture);
            return string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || s == "1";
        }

        private static string GetIoInSourceName(Dictionary<string, object> ioIn, string grp, int idx)
        {
            if (ioIn == null || string.IsNullOrEmpty(grp) || idx <= 0)
                return null;

            Dictionary<string, object> grpDict = GetDict(ioIn, grp);
            if (grpDict == null)
            {
                // Case-insensitive lookup
                foreach (KeyValuePair<string, object> kv in ioIn)
                {
                    if (string.Equals(kv.Key, grp, StringComparison.OrdinalIgnoreCase))
                    {
                        grpDict = kv.Value as Dictionary<string, object>;
                        break;
                    }
                }
            }
            Dictionary<string, object> node = GetIndexedNode(grpDict, idx);
            string rawName = GetStripDirectName(node);
            if (string.IsNullOrWhiteSpace(rawName))
                return null;

            rawName = rawName.Trim();
            string mode = GetString(node, "mode");
            if (string.Equals(mode, "ST", StringComparison.OrdinalIgnoreCase))
            {
                string side = (idx % 2 == 1) ? "L" : "R";
                if (!HasStereoSideSuffix(rawName, side))
                    return rawName + "_" + side;
            }
            else if (string.Equals(mode, "MS", StringComparison.OrdinalIgnoreCase))
            {
                string side = (idx % 2 == 1) ? "M" : "S";
                if (!HasStereoSideSuffix(rawName, side))
                    return rawName + "_" + side;
            }

            return rawName;
        }

        private static bool HasStereoSideSuffix(string name, string side)
        {
            if (string.IsNullOrEmpty(name) || name.Length < 2) return false;
            return name.EndsWith("_" + side, StringComparison.OrdinalIgnoreCase) ||
                   name.EndsWith("-" + side, StringComparison.OrdinalIgnoreCase) ||
                   name.EndsWith(" " + side, StringComparison.OrdinalIgnoreCase);
        }

        private static string GetStripDirectName(Dictionary<string, object> node)
        {
            if (node == null) return null;
            string n = GetString(node, "name");
            if (!string.IsNullOrWhiteSpace(n))
                return n;
            n = GetString(node, "$name");
            if (!string.IsNullOrWhiteSpace(n))
                return n;
            return null;
        }

        private static Dictionary<string, object> GetIndexedNode(Dictionary<string, object> parent, int index1Based)
        {
            if (parent == null) return null;

            // WING snapshots mostly use "1".."64", though some tools use "01".."64" or 0-based "00"
            string k1 = index1Based.ToString(CultureInfo.InvariantCulture);
            object val;
            if (parent.TryGetValue(k1, out val))
                return val as Dictionary<string, object>;

            string k2 = index1Based.ToString("D2", CultureInfo.InvariantCulture);
            if (parent.TryGetValue(k2, out val))
                return val as Dictionary<string, object>;

            // If 0-indexed keys ("00" exists and "40"/"64" does not)
            if (parent.ContainsKey("00") || parent.ContainsKey("0"))
            {
                int zeroIdx = index1Based - 1;
                string z1 = zeroIdx.ToString("D2", CultureInfo.InvariantCulture);
                if (parent.TryGetValue(z1, out val))
                    return val as Dictionary<string, object>;
                string z2 = zeroIdx.ToString(CultureInfo.InvariantCulture);
                if (parent.TryGetValue(z2, out val))
                    return val as Dictionary<string, object>;
            }

            return null;
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object v;
            if (d.TryGetValue(key, out v))
                return v as Dictionary<string, object>;
            return null;
        }

        private static string GetString(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object v;
            if (d.TryGetValue(key, out v) && v != null)
                return Convert.ToString(v, CultureInfo.InvariantCulture);
            return null;
        }

        private static int GetInt(Dictionary<string, object> d, string key, int fallback)
        {
            if (d == null) return fallback;
            object v;
            if (d.TryGetValue(key, out v) && v != null)
            {
                if (v is int) return (int)v;
                if (v is long) return (int)(long)v;
                if (v is double) return (int)(double)v;
                int parsed;
                if (int.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), out parsed))
                    return parsed;
            }
            return fallback;
        }
    }

    /// <summary>
    /// Lightweight, zero-dependency RFC 8259 JSON parser capable of handling arbitrarily large WING .snap files.
    /// </summary>
    internal static class SimpleJson
    {
        private const int MaxNestingDepth = 64;

        public static Dictionary<string, object> ParseObject(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;
            int idx = 0;
            // Strip UTF-8 BOM if present
            if (json.Length > 0 && json[0] == '\uFEFF')
                idx = 1;
            object val = ParseValue(json, ref idx, 0);
            return val as Dictionary<string, object>;
        }

        private static object ParseValue(string s, ref int i, int depth)
        {
            if (depth > MaxNestingDepth)
                throw new InvalidDataException("JSON nesting exceeds maximum allowed depth.");

            SkipWhitespace(s, ref i);
            if (i >= s.Length) return null;

            char c = s[i];
            if (c == '{') return ParseDict(s, ref i, depth + 1);
            if (c == '[') return ParseArray(s, ref i, depth + 1);
            if (c == '"') return ParseString(s, ref i);
            if (c == 't' || c == 'f') return ParseBool(s, ref i);
            if (c == 'n') return ParseNull(s, ref i);
            return ParseNumber(s, ref i);
        }

        private static Dictionary<string, object> ParseDict(string s, ref int i, int depth)
        {
            Dictionary<string, object> dict = new Dictionary<string, object>(StringComparer.Ordinal);
            i++; // '{'
            while (true)
            {
                SkipWhitespace(s, ref i);
                if (i >= s.Length) break;
                if (s[i] == '}')
                {
                    i++;
                    break;
                }
                if (s[i] == ',')
                {
                    i++;
                    continue;
                }
                string key = ParseString(s, ref i);
                SkipWhitespace(s, ref i);
                if (i < s.Length && s[i] == ':') i++;
                object val = ParseValue(s, ref i, depth);
                if (key != null)
                    dict[key] = val;
            }
            return dict;
        }

        private static List<object> ParseArray(string s, ref int i, int depth)
        {
            List<object> list = new List<object>();
            i++; // '['
            while (true)
            {
                SkipWhitespace(s, ref i);
                if (i >= s.Length) break;
                if (s[i] == ']')
                {
                    i++;
                    break;
                }
                if (s[i] == ',')
                {
                    i++;
                    continue;
                }
                list.Add(ParseValue(s, ref i, depth));
            }
            return list;
        }

        private static string ParseString(string s, ref int i)
        {
            if (i >= s.Length || s[i] != '"') return string.Empty;
            i++; // '"'
            StringBuilder sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"')
                    return sb.ToString();
                if (c == '\\' && i < s.Length)
                {
                    char esc = s[i++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 <= s.Length)
                            {
                                ushort hex;
                                if (ushort.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hex))
                                    sb.Append((char)hex);
                                i += 4;
                            }
                            break;
                        default:
                            sb.Append(esc);
                            break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static object ParseBool(string s, ref int i)
        {
            if (i + 4 <= s.Length && string.CompareOrdinal(s, i, "true", 0, 4) == 0)
            {
                i += 4;
                return true;
            }
            if (i + 5 <= s.Length && string.CompareOrdinal(s, i, "false", 0, 5) == 0)
            {
                i += 5;
                return false;
            }
            i++;
            return false;
        }

        private static object ParseNull(string s, ref int i)
        {
            if (i + 4 <= s.Length && string.CompareOrdinal(s, i, "null", 0, 4) == 0)
                i += 4;
            else
                i++;
            return null;
        }

        private static object ParseNumber(string s, ref int i)
        {
            int start = i;
            bool isFloat = false;
            while (i < s.Length)
            {
                char c = s[i];
                if ((c >= '0' && c <= '9') || c == '-' || c == '+')
                {
                    i++;
                }
                else if (c == '.' || c == 'e' || c == 'E')
                {
                    isFloat = true;
                    i++;
                }
                else
                {
                    break;
                }
            }
            string token = s.Substring(start, i - start);
            if (!isFloat)
            {
                long lv;
                if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out lv))
                {
                    if (lv >= int.MinValue && lv <= int.MaxValue)
                        return (int)lv;
                    return lv;
                }
            }
            double dv;
            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out dv))
                return dv;
            return 0;
        }

        private static void SkipWhitespace(string s, ref int i)
        {
            while (i < s.Length)
            {
                char c = s[i];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                    i++;
                else
                    break;
            }
        }
    }
}
