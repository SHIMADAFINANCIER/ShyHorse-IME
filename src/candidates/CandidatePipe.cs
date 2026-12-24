using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Matou
{
    internal sealed class CandidateRow
    {
        internal readonly string Kind, Text, Tail;

        internal CandidateRow(string kind, string text, string tail)
        {
            Kind = kind;
            Text = text;
            Tail = tail;
        }
    }

    internal sealed class CandidateMenu
    {
        // V, selected, spelling, then up to six (kind, text, remaining spelling)
        // triples. A adds segment count, preview and the original-choice flag
        // before the same triples. An empty final spelling tail is meaningful.
        internal const int MaxRows = 6;
        const int MaxSpelling = 512, MaxText = 1536;
        internal const int MaxBytes = 3 * (MaxSpelling + MaxText + MaxRows * (MaxText + MaxSpelling)) + 64;
        static readonly Regex UnsafeText = new Regex(@"[\p{Cc}\u2028\u2029]");
        internal readonly string Spelling;
        internal readonly CandidateRow[] Rows;
        internal readonly int AutoCount;
        internal readonly string AutoPreview;
        internal readonly bool AllowOriginal;

        internal CandidateMenu(string spelling, CandidateRow[] rows) : this(spelling, rows, 0, "", false) { }

        internal CandidateMenu(string spelling, CandidateRow[] rows, int autoCount, string autoPreview, bool allowOriginal)
        {
            Spelling = spelling;
            Rows = rows;
            AutoCount = autoCount;
            AutoPreview = autoPreview ?? "";
            AllowOriginal = allowOriginal;
        }

        static bool Valid(string value, int limit)
        {
            return value.Length <= limit && !UnsafeText.IsMatch(value);
        }

        internal static CandidateMenu Parse(string line, out int selected)
        {
            selected = -1;
            if (line == null || line.Length < 5 || line[1] != '\t' || line[3] != '\t') return null;
            bool legacy = line[0] == 'M', automatic = line[0] == 'A';
            if (!legacy && !automatic && line[0] != 'V') return null;
            int header = automatic ? 6 : 3;
            var fields = line.Split(new[] { '\t' }, header + 1 + MaxRows * 3);
            // During a live update the old Lua session may still send a seven-row text-only page.
            int count = legacy ? fields.Length - 2 : (fields.Length - header) / 3;
            if (count < 1 || count > (legacy ? 7 : MaxRows)) return null;
            if (!legacy && fields.Length != header + count * 3) return null;
            int index = line[2] - '0';
            if (index < 0 || index >= count) return null;
            string spelling = legacy ? "" : fields[2];
            if (!Valid(spelling, MaxSpelling)) return null;
            int pieces = 0;
            if (automatic && (!Regex.IsMatch(fields[3], @"\A[1-9][0-9]?\z") ||
                !int.TryParse(fields[3], out pieces) || pieces > 48 ||
                string.IsNullOrWhiteSpace(fields[4]) || !Valid(fields[4], MaxText) ||
                (fields[5] != "0" && fields[5] != "1"))) return null;
            var rows = new CandidateRow[count];
            for (int i = 0; i < count; ++i)
            {
                int start = header + i * 3;
                string kind = legacy ? "N" : fields[start];
                string text = legacy ? fields[2 + i] : fields[start + 1];
                string tail = legacy ? "" : fields[start + 2];
                if (kind.Length != 1 || "NWPSFR".IndexOf(kind[0]) < 0 ||
                    text.Length == 0 || !Valid(text, MaxText) || !Valid(tail, MaxSpelling)) return null;
                rows[i] = new CandidateRow(kind, text, tail);
            }
            selected = index;
            return automatic ? new CandidateMenu(spelling, rows, pieces, fields[4], fields[5] == "1") :
                new CandidateMenu(spelling, rows);
        }
    }

    // Only the two strings currently needed for display cross the local pipe.
    // The queue and every decision about committing text stay inside Rime.
    internal sealed class SegmentProgress
    {
        static readonly Regex Packet = new Regex(
            @"\AP\t(pick|confirm|autoConfirm|sent|ready|done)\t([1-9][0-9]?)\t([1-9][0-9]?)\t([^\p{Cc}\u2028\u2029]{1,1536})\t([^\p{Cc}\u2028\u2029]{0,1536})\z");
        internal readonly string Phase, Text, Detail;
        internal readonly int Index, Total;
        internal bool IsConfirmation { get { return Phase == "confirm" || Phase == "autoConfirm"; } }

        SegmentProgress(GroupCollection data)
        {
            Phase = data[1].Value;
            Index = int.Parse(data[2].Value);
            Total = int.Parse(data[3].Value);
            Text = data[4].Value;
            Detail = data[5].Value;
        }
        internal static SegmentProgress Parse(string line)
        {
            var match = Packet.Match(line);
            if (!match.Success) return null;
            var value = new SegmentProgress(match.Groups);
            if (value.Index > value.Total || value.Total > 48) return null;
            // While picking, the final number of pieces isn't known yet.
            if (value.Phase == "pick" && value.Total != value.Index + 1) return null;
            if (value.IsConfirmation && value.Index != value.Total) return null;
            return value;
        }
    }

    // Receives a local, one-way, per-user stream of menu and progress snapshots.
    // Reading is independent of rendering so UI latency cannot hold up the IME.
    internal sealed class CandidatePipe : IDisposable
    {
        const int Slots = 3;
        readonly object gate = new object();
        readonly string name;
        readonly Action<int,CandidateMenu> onMenu;
        readonly Action<SegmentProgress> onProgress;
        readonly NamedPipeServerStream[] streams = new NamedPipeServerStream[Slots];
        readonly PipeSecurity policy;
        readonly UTF8Encoding utf = new UTF8Encoding(false, true);
        volatile bool stopped;
        long serial, menuOwner, progressOwner;

        internal CandidatePipe(string channel, Action<int,CandidateMenu> onMenu, Action<SegmentProgress> onProgress = null)
        {
            if (channel == null || !Regex.IsMatch(channel, @"\A[0-9a-f]{32}\z"))
                throw new ArgumentException("候选窗的本地通道配置无效。");
            name = "Matou.Candidates." + channel;
            this.onMenu = onMenu;
            this.onProgress = onProgress;
            policy = new PipeSecurity();
            policy.SetAccessRuleProtection(true, false);
            policy.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                PipeAccessRights.FullControl, AccessControlType.Deny));
            using (var who = WindowsIdentity.GetCurrent())
                policy.AddAccessRule(new PipeAccessRule(who.User, PipeAccessRights.FullControl, AccessControlType.Allow));
        }

        NamedPipeServerStream Open()
        {
            return new NamedPipeServerStream(name, PipeDirection.In, Slots, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 65536, 0, policy);
        }

        internal void Start()
        {
            lock (gate)
            {
                if (stopped || streams[0] != null) throw new InvalidOperationException();
                try
                {
                    for (int i = 0; i < Slots; i++) streams[i] = Open();
                    for (int i = 0; i < Slots; i++)
                    {
                        var worker = new Thread(Run) { IsBackground = true, Name = "Matou menu pipe " + i };
                        worker.Start(i);
                    }
                }
                catch { Dispose(); throw; }
            }
        }

        void Run(object index)
        {
            int id = (int)index;
            while (!stopped)
            {
                NamedPipeServerStream pipe = null;
                long owner = 0;
                try
                {
                    lock (gate)
                    {
                        if (stopped) return;
                        if (streams[id] == null) streams[id] = Open();
                        pipe = streams[id];
                    }
                    pipe.WaitForConnection();
                    owner = Interlocked.Increment(ref serial);
                    ReadPackets(pipe, owner);
                }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
                catch (DecoderFallbackException) { }
                catch (UnauthorizedAccessException) { }
                catch (InvalidOperationException) { if (stopped) return; }
                finally
                {
                    lock (gate)
                    {
                        if (owner != 0 && !stopped)
                        {
                            ClearMenu(owner);
                            ClearProgress(owner);
                        }
                        if (pipe != null) pipe.Dispose();
                        streams[id] = null;
                    }
                }
                if (pipe == null && !stopped) Thread.Sleep(250);
            }
        }

        // Called under gate. A superseded client closing must not hide the
        // current client's view. A menu can close while its queue stays valid.
        void ClearMenu(long owner)
        {
            if (menuOwner != owner) return;
            menuOwner = 0;
            onMenu(-1, null);
        }

        void ClearProgress(long owner)
        {
            if (progressOwner != owner) return;
            progressOwner = 0;
            if (onProgress != null) onProgress(null);
        }

        void ReadPackets(Stream stream, long owner)
        {
            // A UTF-16 unit requires at most three bytes in valid UTF-8.
            var data = new byte[CandidateMenu.MaxBytes];
            int used = 0;
            while (!stopped && used < data.Length)
            {
                int n = stream.Read(data, used, data.Length - used);
                if (n == 0) return;
                int end = used + n, start = 0;
                for (int i = used; i < end; i++)
                {
                    if (data[i] != (byte)'\n') continue;
                    var line = utf.GetString(data, start, i - start);
                    start = i + 1;
                    if (line == "C") return;
                    if (line == "H" || line == "X")
                    {
                        lock (gate)
                        {
                            if (stopped) return;
                            if (line == "H") ClearMenu(owner);
                            else ClearProgress(owner);
                        }
                        continue;
                    }
                    if (line.StartsWith("P\t", StringComparison.Ordinal))
                    {
                        var value = SegmentProgress.Parse(line);
                        if (value == null) return;
                        lock (gate)
                        {
                            if (stopped) return;
                            progressOwner = owner;
                            if (onProgress != null) onProgress(value);
                        }
                        continue;
                    }
                    int selected;
                    var page = CandidateMenu.Parse(line, out selected);
                    if (page == null) return;
                    lock (gate)
                    {
                        if (stopped) return;
                        menuOwner = owner;
                        onMenu(selected, page);
                    }
                }
                used = end - start;
                if (start > 0 && used > 0) Buffer.BlockCopy(data, start, data, 0, used);
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (stopped) return;
                stopped = true;
                foreach (var pipe in streams) if (pipe != null) pipe.Dispose();
            }
        }
    }
}
