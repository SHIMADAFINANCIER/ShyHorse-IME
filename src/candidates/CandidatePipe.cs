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
    // Receives only a local, one-way, per-user stream of Rime menu snapshots.
    // Reading is independent of rendering so UI latency cannot hold up the IME.
    internal sealed class CandidatePipe : IDisposable
    {
        const int Slots = 3;
        readonly object gate = new object();
        readonly string name;
        readonly Action<int,string[]> onMenu;
        readonly NamedPipeServerStream[] streams = new NamedPipeServerStream[Slots];
        readonly PipeSecurity policy;
        readonly UTF8Encoding utf = new UTF8Encoding(false, true);
        volatile bool stopped;
        long serial, lastOwner;

        internal CandidatePipe(string channel, Action<int,string[]> onMenu)
        {
            if (channel == null || !Regex.IsMatch(channel, @"\A[0-9a-f]{32}\z"))
                throw new ArgumentException("候选窗的本地通道配置无效。");
            name = "Matou.Candidates." + channel;
            this.onMenu = onMenu;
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
                        if (owner != 0 && owner == lastOwner && !stopped)
                        {
                            lastOwner = 0;
                            onMenu(-1, new string[0]);
                        }
                        if (pipe != null) pipe.Dispose();
                        streams[id] = null;
                    }
                }
                if (pipe == null && !stopped) Thread.Sleep(250);
            }
        }

        void ReadPackets(Stream stream, long owner)
        {
            var data = new byte[12288];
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
                    if (line.Length < 5 || line[0]!='M' || line[1]!='\t' || line[3]!='\t') return;
                    int selected = line[2] - '0';
                    var items = line.Substring(4).Split('\t');
                    if (items.Length > 7 || selected < 0 || selected >= items.Length) return;
                    foreach (string item in items)
                        if (item.Length > 1536 || item.Length == 0 || item.IndexOf('\0') >= 0) return;
                    lock (gate)
                    {
                        if (stopped) return;
                        lastOwner = owner;
                        onMenu(selected, items);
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
