using System;
using System.Collections.Generic;
using System.Linq;

namespace PhoenixQuest
{
    public static class QuestEndpoints
    {
        public static bool Allowed(string method, string path)
        {
            if (method == "GET")
            {
                return path == "/users/@me" || path == "/quests/@me";
            }
            return false;
        }
    }

    public sealed class QuestWatcher
    {
        readonly HashSet<string> attempted = new HashSet<string>();
        string accountKey;
        static string Key(Quest q) { return q.Id + ":" + q.EnrolledAt.UtcTicks; }
        public Quest Take(string account, List<Quest> list)
        {
            if (accountKey != account)
            {
                accountKey = account; attempted.Clear();
            }
            var next = list.Where(q => q.Active && q.IsPlayTime && !attempted.Contains(Key(q))).OrderBy(q => Math.Max(0, q.Target - q.Done)).ThenByDescending(q => q.EnrolledAt).FirstOrDefault();
            if (next != null) attempted.Add(Key(next));
            return next;
        }
        public void IncludeAccepted() { attempted.Clear(); }
        public void Retry(Quest quest) { if (quest != null) attempted.Remove(Key(quest)); }
    }
}
