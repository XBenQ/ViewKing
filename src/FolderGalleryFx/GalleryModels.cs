using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FolderGallery
{
    public sealed class LibrarySummary
    {
        public string id { get; set; }
        public string name { get; set; }
        public string rootPath { get; set; }
        public int totalFiles { get; set; }
        public int imageCount { get; set; }
        public int videoCount { get; set; }
        public int folderCount { get; set; }
        public long totalBytes { get; set; }
        public long scannedAtMs { get; set; }
        public double lastScanSec { get; set; }
    }

    public sealed class MediaEntry
    {
        public string relPath { get; set; }
        public string folder { get; set; }
        public string name { get; set; }
        public string ext { get; set; }
        public string kind { get; set; }
        public long size { get; set; }
        public long mtimeMs { get; set; }
    }

    public sealed class LibraryIndex
    {
        public LibrarySummary summary { get; set; }
        public List<MediaEntry> items { get; set; }
    }

    public sealed class ProgressEvent
    {
        public string jobId { get; set; }
        public string type { get; set; }
        public string state { get; set; }
        public string stage { get; set; }
        public double percent { get; set; }
        public int doneUnits { get; set; }
        public int totalUnits { get; set; }
        public int foundFiles { get; set; }
        public int imageCount { get; set; }
        public int videoCount { get; set; }
        public string currentPath { get; set; }
        public double elapsedSec { get; set; }
        public string libraryId { get; set; }
        public string error { get; set; }
    }

    public static class FastJson
    {
        public static void AppendEscaped(StringBuilder sb, string s)
        {
            sb.Append('"');
            if (s != null)
            {
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    switch (c)
                    {
                        case '"': sb.Append("\\\""); break;
                        case '\\': sb.Append("\\\\"); break;
                        case '\b': sb.Append("\\b"); break;
                        case '\f': sb.Append("\\f"); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\t': sb.Append("\\t"); break;
                        default:
                            if (c < ' ')
                                sb.Append("\\u").Append(((int)c).ToString("x4"));
                            else
                                sb.Append(c);
                            break;
                    }
                }
            }
            sb.Append('"');
        }

        public static string SerializeSummary(LibrarySummary s)
        {
            StringBuilder sb = new StringBuilder(256);
            AppendSummary(sb, s);
            return sb.ToString();
        }

        public static void AppendSummary(StringBuilder sb, LibrarySummary s)
        {
            sb.Append("{\"id\":"); AppendEscaped(sb, s.id);
            sb.Append(",\"name\":"); AppendEscaped(sb, s.name);
            sb.Append(",\"rootPath\":"); AppendEscaped(sb, s.rootPath);
            sb.Append(",\"totalFiles\":").Append(s.totalFiles);
            sb.Append(",\"imageCount\":").Append(s.imageCount);
            sb.Append(",\"videoCount\":").Append(s.videoCount);
            sb.Append(",\"folderCount\":").Append(s.folderCount);
            sb.Append(",\"totalBytes\":").Append(s.totalBytes);
            sb.Append(",\"scannedAtMs\":").Append(s.scannedAtMs);
            sb.Append(",\"lastScanSec\":").Append(s.lastScanSec.ToString("0.###", CultureInfo.InvariantCulture));
            sb.Append('}');
        }

        public static string SerializeRegistry(List<LibrarySummary> list)
        {
            StringBuilder sb = new StringBuilder(list.Count * 220 + 4);
            sb.Append('[');
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0) sb.Append(',');
                AppendSummary(sb, list[i]);
            }
            sb.Append(']');
            return sb.ToString();
        }

        public static string SerializeIndex(LibraryIndex idx)
        {
            StringBuilder sb = new StringBuilder(idx.items.Count * 140 + 300);
            sb.Append("{\"summary\":");
            AppendSummary(sb, idx.summary);
            sb.Append(",\"items\":[");
            for (int i = 0; i < idx.items.Count; i++)
            {
                if (i > 0) sb.Append(',');
                MediaEntry it = idx.items[i];
                sb.Append("{\"relPath\":"); AppendEscaped(sb, it.relPath);
                sb.Append(",\"folder\":"); AppendEscaped(sb, it.folder);
                sb.Append(",\"name\":"); AppendEscaped(sb, it.name);
                sb.Append(",\"ext\":"); AppendEscaped(sb, it.ext);
                sb.Append(",\"kind\":"); AppendEscaped(sb, it.kind);
                sb.Append(",\"size\":").Append(it.size);
                sb.Append(",\"mtimeMs\":").Append(it.mtimeMs);
                sb.Append('}');
            }
            sb.Append("]}");
            return sb.ToString();
        }

        public static string SerializeProgress(ProgressEvent e)
        {
            StringBuilder sb = new StringBuilder(256);
            sb.Append("{\"jobId\":"); AppendEscaped(sb, e.jobId);
            sb.Append(",\"type\":"); AppendEscaped(sb, e.type);
            sb.Append(",\"state\":"); AppendEscaped(sb, e.state);
            sb.Append(",\"stage\":"); AppendEscaped(sb, e.stage);
            sb.Append(",\"percent\":").Append(e.percent.ToString("0.#", CultureInfo.InvariantCulture));
            sb.Append(",\"doneUnits\":").Append(e.doneUnits);
            sb.Append(",\"totalUnits\":").Append(e.totalUnits);
            sb.Append(",\"foundFiles\":").Append(e.foundFiles);
            sb.Append(",\"imageCount\":").Append(e.imageCount);
            sb.Append(",\"videoCount\":").Append(e.videoCount);
            sb.Append(",\"currentPath\":"); AppendEscaped(sb, e.currentPath);
            sb.Append(",\"elapsedSec\":").Append(e.elapsedSec.ToString("0.###", CultureInfo.InvariantCulture));
            if (e.libraryId != null) { sb.Append(",\"libraryId\":"); AppendEscaped(sb, e.libraryId); }
            if (e.error != null) { sb.Append(",\"error\":"); AppendEscaped(sb, e.error); }
            sb.Append('}');
            return sb.ToString();
        }

        public static string OkJson() { return "{\"ok\":true}"; }

        public static string ErrorJson(string msg)
        {
            StringBuilder sb = new StringBuilder(msg == null ? 24 : msg.Length + 24);
            sb.Append("{\"error\":");
            AppendEscaped(sb, msg ?? "錯誤");
            sb.Append('}');
            return sb.ToString();
        }
    }
}
