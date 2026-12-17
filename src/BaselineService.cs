using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace OptiToggle
{
    public class BaselineService
    {
        private readonly string _dataDir;
        private readonly string _baselinePath;
        private readonly string _historyPath;
        private readonly JavaScriptSerializer _json;

        public BaselineService(string dataDir)
        {
            if (string.IsNullOrEmpty(dataDir))
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                _dataDir = Path.Combine(localAppData, "OptiToggle");
            }
            else
            {
                _dataDir = dataDir;
            }
            _baselinePath = Path.Combine(_dataDir, "baseline.json");
            _historyPath = Path.Combine(_dataDir, "history.jsonl");
            _json = new JavaScriptSerializer();
            _json.MaxJsonLength = 10 * 1024 * 1024;
        }

        public string DataDir { get { return _dataDir; } }
        public string BaselinePath { get { return _baselinePath; } }
        public string HistoryPath { get { return _historyPath; } }

        public BaselineStore LoadStore()
        {
            try
            {
                if (!File.Exists(_baselinePath))
                {
                    return new BaselineStore();
                }
                string raw = File.ReadAllText(_baselinePath, Encoding.UTF8);
                if (string.IsNullOrEmpty(raw))
                {
                    return new BaselineStore();
                }
                BaselineStore store = _json.Deserialize<BaselineStore>(raw);
                if (store == null)
                {
                    return new BaselineStore();
                }
                if (store.Baselines == null)
                {
                    store.Baselines = new Dictionary<string, OptimizationBaseline>(StringComparer.OrdinalIgnoreCase);
                }
                else
                {
                    // Re-wrap with case-insensitive comparer after deserialization
                    Dictionary<string, OptimizationBaseline> normalized = new Dictionary<string, OptimizationBaseline>(StringComparer.OrdinalIgnoreCase);
                    foreach (KeyValuePair<string, OptimizationBaseline> kv in store.Baselines)
                    {
                        normalized[kv.Key] = kv.Value;
                    }
                    store.Baselines = normalized;
                }
                return store;
            }
            catch
            {
                return new BaselineStore();
            }
        }

        public void SaveStore(BaselineStore store)
        {
            if (store == null) return;
            Directory.CreateDirectory(_dataDir);
            string payload = _json.Serialize(store);
            string tempPath = _baselinePath + ".tmp";
            File.WriteAllText(tempPath, payload, Encoding.UTF8);
            if (File.Exists(_baselinePath))
            {
                File.Replace(tempPath, _baselinePath, null);
            }
            else
            {
                File.Move(tempPath, _baselinePath);
            }
        }

        public void AppendHistory(HistoryRecord record)
        {
            if (record == null) return;
            try
            {
                Directory.CreateDirectory(_dataDir);
                if (string.IsNullOrEmpty(record.TimestampUtc))
                {
                    record.TimestampUtc = DateTime.UtcNow.ToString("o");
                }
                string line = _json.Serialize(record) + Environment.NewLine;
                File.AppendAllText(_historyPath, line, Encoding.UTF8);
            }
            catch
            {
            }
        }

        public List<HistoryRecord> LoadHistory(int maxEntries)
        {
            List<HistoryRecord> items = new List<HistoryRecord>();
            try
            {
                if (!File.Exists(_historyPath)) return items;
                string[] lines = File.ReadAllLines(_historyPath, Encoding.UTF8);
                for (int i = lines.Length - 1; i >= 0 && items.Count < maxEntries; i--)
                {
                    string line = lines[i];
                    if (string.IsNullOrEmpty(line)) continue;
                    try
                    {
                        HistoryRecord rec = _json.Deserialize<HistoryRecord>(line);
                        if (rec != null) items.Add(rec);
                    }
                    catch { }
                }
            }
            catch
            {
            }
            return items;
        }
    }
}
