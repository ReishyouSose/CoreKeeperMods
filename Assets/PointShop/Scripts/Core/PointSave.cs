using Newtonsoft.Json;
using PugMod;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Unity.Entities;
using UnityEngine;

namespace Assets.PointShop.Scripts.Core
{
    public class PointSave
    {
        internal static PointSave Ins { get; private set; }
        private Dictionary<string, List<SerializedPointCurrency>> pointsByPlayer;
        private const string Path = "PointShop/Point.json";
        private static readonly Encoding UTF8NoBom = new UTF8Encoding(false);
        public void Load()
        {
            Ins = this;
            var sys = API.ConfigFilesystem;
            if (sys.FileExists(Path))
            {
                var data = sys.Read(Path);
                pointsByPlayer = JsonConvert.DeserializeObject<Dictionary<string, List<SerializedPointCurrency>>>(UTF8NoBom.GetString(data));
            }
            else
            {
                pointsByPlayer = new();
            }
        }
        public void Save()
        {
            var player = Manager.main.player;
            bool debugMode = PointShop.DebugMode.Value;
            if (debugMode)
                Debug.Log("Try Save");
            if (player == null)
            {
                if (debugMode)
                    Debug.Log("player null");
                return;
            }
            var entity = player.entity;
            var em = player.world.EntityManager;
            if (em.HasBuffer<PointCurrencyBuffer>(entity))
            {
                var points = em.GetBuffer<PointCurrencyBuffer>(entity);
                var playerGuid = Manager.saves.GetCharacterGuid().ToString();
                if (debugMode)
                {
                    Debug.Log("get hash: " + playerGuid);
                }
                List<SerializedPointCurrency> news = new();
                foreach (var point in points)
                {
                    if (debugMode)
                    {
                        Debug.Log("point in zone" + point.Zone.Value + " " + point.Explore + point.Chest + point.Enemy + point.Boss);
                    }
                    news.Add(point);
                }
                if (debugMode)
                    Debug.Log("total point in list " + news.Sum(x => x.Explore + x.Chest + x.Enemy + x.Boss));
                pointsByPlayer[playerGuid] = news;
                API.ConfigFilesystem.Write(Path, UTF8NoBom.GetBytes(JsonConvert.SerializeObject(pointsByPlayer, Formatting.Indented)));
            }
            else
                if (debugMode)
                    Debug.Log("entity no buffer");
        }
        public bool TryGetData(out List<SerializedPointCurrency> points)
        {
            return pointsByPlayer.TryGetValue(Manager.saves.GetCharacterGuid().ToString(), out points);
        }
    }
}
