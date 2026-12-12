using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace PhoenixQuest
{
    // Preserve opaque protobuf fields, including custom status and expiry dates.
    public sealed class ProtoField
    {
        public int Number, Wire;
        public ulong Value;
        public byte[] Raw, Data;
    }
    public static class PrivacyProto
    {
        static ulong ReadVarint(byte[] bytes, ref int offset)
        {
            ulong value = 0;
            for (int shift = 0; shift < 70; shift += 7)
            {
                if (offset >= bytes.Length) throw new FormatException("Truncated settings protobuf.");
                byte next = bytes[offset++];
                if (shift == 63 && next > 1) throw new FormatException("Invalid settings varint.");
                value |= (ulong)(next & 127) << shift;
                if ((next & 128) == 0) return value;
            }
            throw new FormatException("Invalid settings varint.");
        }
        public static List<ProtoField> Fields(byte[] bytes)
        {
            var result = new List<ProtoField>();
            for (int offset = 0; offset < bytes.Length; )
            {
                int start = offset;
                ulong tag = ReadVarint(bytes, ref offset);
                if (tag >> 3 == 0 || tag >> 3 > 536870911) throw new FormatException("Invalid settings field.");
                var field = new ProtoField { Number = (int)(tag >> 3), Wire = (int)(tag & 7) };
                if (field.Wire == 0) field.Value = ReadVarint(bytes, ref offset);
                else
                {
                    ulong length;
                    if (field.Wire == 1) length = 8;
                    else if (field.Wire == 5) length = 4;
                    else if (field.Wire == 2) length = ReadVarint(bytes, ref offset);
                    else throw new FormatException("Unsupported settings wire type.");
                    if (length > (ulong)(bytes.Length - offset)) throw new FormatException("Truncated settings field.");
                    field.Data = bytes.Skip(offset).Take((int)length).ToArray();
                    offset += (int)length;
                }
                field.Raw = bytes.Skip(start).Take(offset - start).ToArray();
                result.Add(field);
            }
            return result;
        }
        static byte[] Varint(ulong value)
        {
            var result = new List<byte>();
            do { byte next = (byte)(value & 127); value >>= 7; result.Add((byte)(next | (value > 0 ? 128 : 0))); } while (value > 0);
            return result.ToArray();
        }
        public static byte[] Message(int field, byte[] payload)
        {
            return Varint(((ulong)field << 3) | 2).Concat(Varint((ulong)payload.Length)).Concat(payload).ToArray();
        }
        public static byte[] MessageData(IEnumerable<ProtoField> fields, int number)
        {
            return fields.Where(f => f.Number == number && f.Wire == 2).SelectMany(f => f.Data).ToArray();
        }
    }
    public sealed class ActivitySettings
    {
        readonly byte[] status;
        public bool Sharing { get; private set; }
        public ulong Version { get; private set; }
        public ActivitySettings(byte[] protobuf)
        {
            var fields = PrivacyProto.Fields(protobuf);
            var versions = PrivacyProto.Fields(PrivacyProto.MessageData(fields, 1));
            Version = versions.Where(f => f.Number == 3 && f.Wire == 0).Select(f => f.Value).LastOrDefault();
            status = PrivacyProto.MessageData(fields, 11);
            var statusFields = PrivacyProto.Fields(status);
            var wrappers = statusFields.Where(f => f.Number == 3 && f.Wire == 2).ToList();
            Sharing = wrappers.Count == 0 || PrivacyProto.Fields(wrappers.SelectMany(f => f.Data).ToArray()).Where(f => f.Number == 1 && f.Wire == 0).Select(f => f.Value != 0).LastOrDefault();
        }
        public static ActivitySettings FromResponse(object response)
        {
            if (!(Json.At(response, "settings") is string)) throw new FormatException("Missing settings protobuf.");
            string value = Json.Text(response, "settings");
            if (value.Length > 5242880) throw new FormatException("Settings protobuf is too large.");
            return new ActivitySettings(Convert.FromBase64String(value));
        }
        public object Patch(bool sharing)
        {
            var preserved = PrivacyProto.Fields(status).Where(f => f.Number != 3).SelectMany(f => f.Raw);
            var updated = preserved.Concat(PrivacyProto.Message(3, new byte[] { 8, (byte)(sharing ? 1 : 0) })).ToArray();
            return new { settings = Convert.ToBase64String(PrivacyProto.Message(11, updated)), required_data_version = Version };
        }
    }
    public interface IActivitySettings
    {
        Task<ActivitySettings> ReadActivity(CancellationToken token);
        Task<bool> WriteActivity(ActivitySettings snapshot, bool sharing, CancellationToken token);
    }
    public interface IPrivacyRecovery
    {
        bool Pending { get; }
        void Save();
        void Clear();
    }
    public sealed class PrivacyRecovery : IPrivacyRecovery
    {
        readonly string file;
        public PrivacyRecovery(string accountKey)
        {
            if (accountKey.Any(c => !char.IsLetterOrDigit(c) && c != ':')) throw new ArgumentException("Invalid account key.");
            file = Path.Combine(Resources.DataDirectory, "activity-privacy-" + accountKey.Replace(':', '-') + ".pending");
        }
        public bool Pending { get { return File.Exists(file); } }
        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, "Restore Share my activity to true for this account. No credentials stored.");
        }
        public void Clear() { if (File.Exists(file)) File.Delete(file); }
    }
    public sealed class ActivityPrivacy
    {
        readonly IActivitySettings settings;
        readonly IPrivacyRecovery recovery;
        public ActivityPrivacy(IActivitySettings settings, IPrivacyRecovery recovery) { this.settings = settings; this.recovery = recovery; }
        public async Task Recover()
        {
            if (!recovery.Pending) return;
            using (var timeout = new CancellationTokenSource(15000))
            {
                var current = await settings.ReadActivity(timeout.Token);
                if (!current.Sharing && !await settings.WriteActivity(current, true, timeout.Token))
                    throw new InvalidOperationException("Activity settings changed. Restart to restore sharing.");
                var confirmed = await settings.ReadActivity(timeout.Token);
                if (!confirmed.Sharing) throw new InvalidOperationException("Could not restore activity sharing. Restart the helper.");
                recovery.Clear();
            }
        }
        public async Task RunHidden(Func<Task> work, CancellationToken token)
        {
            await Recover();
            Exception failure = null;
            try
            {
                var original = await settings.ReadActivity(token);
                if (original.Sharing)
                {
                    recovery.Save();
                    // Finish the conditional privacy write before reacting to Stop,
                    // so cancellation cannot skip restoration after a successful write.
                    using (var timeout = new CancellationTokenSource(15000))
                    {
                        if (!await settings.WriteActivity(original, false, timeout.Token))
                        {
                            recovery.Clear();
                            throw new InvalidOperationException("Activity settings changed. Exit and restart the helper.");
                        }
                        var confirmed = await settings.ReadActivity(timeout.Token);
                        if (confirmed.Sharing) throw new InvalidOperationException("Cannot hide activity. The game was not started.");
                    }
                }
                token.ThrowIfCancellationRequested();
                await work();
            }
            catch (Exception ex) { failure = ex; }
            // This cleanup intentionally does not use the cancelled quest token.
            try { await Recover(); }
            catch (Exception ex) { throw new InvalidOperationException("Sharing restore pending. Restart the helper when connected.", ex); }
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
