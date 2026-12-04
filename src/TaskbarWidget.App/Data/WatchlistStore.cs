using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace TaskbarWidget.App.Data
{
    public sealed class WatchlistStore
    {
        private readonly List<WatchItem> _items = new List<WatchItem>();

        public WatchlistStore()
        {
            Load();
        }

        public IReadOnlyList<WatchItem> Items => _items;

        public bool Contains(string secid)
        {
            return _items.Any(i => i.Secid == secid);
        }

        public bool Add(string code, int market, string name, string eastSecid)
        {
            if (string.IsNullOrWhiteSpace(code))
            {
                return false;
            }

            code = code.Trim();
            var item = new WatchItem
            {
                Code = code,
                Market = market,
                Name = string.IsNullOrWhiteSpace(name) ? code : name,
                EastSecid = eastSecid ?? string.Empty
            };

            if (_items.Any(i => i.Secid == item.Secid))
            {
                return false;
            }

            _items.Add(item);
            Save();
            return true;
        }

        public bool Reorder(string secid, string beforeSecid)
        {
            var index = _items.FindIndex(i => i.Secid == secid);
            if (index < 0)
            {
                return false;
            }

            var item = _items[index];
            _items.RemoveAt(index);

            var target = string.IsNullOrEmpty(beforeSecid)
                ? _items.Count
                : _items.FindIndex(i => i.Secid == beforeSecid);
            if (target < 0)
            {
                target = _items.Count;
            }

            _items.Insert(target, item);
            Save();
            return true;
        }

        public void Clear()
        {
            _items.Clear();
            Save();
        }

        public WatchItem Remove(string secid)
        {
            var index = _items.FindIndex(i => i.Secid == secid);
            if (index < 0)
            {
                return null;
            }

            var item = _items[index];
            _items.RemoveAt(index);
            Save();
            return item;
        }

        public bool Move(string secid, int delta)
        {
            var index = _items.FindIndex(i => i.Secid == secid);
            if (index < 0)
            {
                return false;
            }

            var target = index + delta;
            if (target < 0 || target >= _items.Count)
            {
                return false;
            }

            var item = _items[index];
            _items.RemoveAt(index);
            _items.Insert(target, item);
            Save();
            return true;
        }

        public void UpdateName(string secid, string name)
        {
            var item = _items.FirstOrDefault(i => i.Secid == secid);
            if (item == null || string.IsNullOrWhiteSpace(name) || item.Name == name)
            {
                return;
            }

            item.Name = name;
            Save();
        }

        /// <summary>
        /// 设置一个个股是否参与悬浮条轮播，状态有变化时保存。
        /// </summary>
        /// <param name="secid">个股标识。</param>
        /// <param name="selected">true 表示参与轮播。</param>
        /// <returns>找到该个股时返回 true。</returns>
        public bool SetStripSelected(string secid, bool selected)
        {
            var item = _items.FirstOrDefault(i => i.Secid == secid);
            if (item == null)
            {
                return false;
            }

            if (item.ShowInStrip == selected)
            {
                return true;
            }

            item.ShowInStrip = selected;
            Save();
            return true;
        }

        /// <summary>
        /// 全部加入或全部移出悬浮条轮播；状态没有变化时不重复保存。
        /// </summary>
        /// <param name="selected">true 表示全部参与轮播。</param>
        public void SetAllStripSelected(bool selected)
        {
            if (_items.All(i => i.ShowInStrip == selected))
            {
                return;
            }

            foreach (var item in _items)
            {
                item.ShowInStrip = selected;
            }

            Save();
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(AppPaths.WatchlistFile))
                {
                    return;
                }

                var json = File.ReadAllText(AppPaths.WatchlistFile);
                var items = JsonConvert.DeserializeObject<List<WatchItem>>(json, JsonDefaults.Settings);
                if (items == null)
                {
                    return;
                }

                foreach (var item in items)
                {
                    if (!string.IsNullOrWhiteSpace(item.Code) &&
                        item.Market >= 0 && item.Market <= 3 &&
                        _items.All(i => i.Secid != item.Secid))
                    {
                        _items.Add(item);
                    }
                }
            }
            catch (Exception ex)
            {
                AppPaths.Log("watchlist load: " + ex.Message);
            }
        }

        private void Save()
        {
            try
            {
                AppPaths.AtomicWriteAllText(
                    AppPaths.WatchlistFile,
                    JsonConvert.SerializeObject(_items, JsonDefaults.Settings));
            }
            catch (Exception ex)
            {
                AppPaths.Log("watchlist save: " + ex.Message);
            }
        }
    }
}
