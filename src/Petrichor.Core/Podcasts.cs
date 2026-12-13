using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Petrichor.Core
{
    public sealed class Podcast
    {
        public long Id { get; set; }
        public string Name { get; set; }
        public string Host { get; set; }
        public string CoverUrl { get; set; }
        public int Count { get; set; }
    }

    public sealed partial class NeteaseClient
    {
        public async Task<SearchPage<Podcast>> SearchPodcastsAsync(string query, int limit = 30, int offset = 0, CancellationToken ct = default(CancellationToken))
        {
            var result = (await SearchAsync(query, 1009, limit, offset, ct).ConfigureAwait(false))["result"] as JObject;
            var rows = result?["djRadios"] as JArray ?? new JArray();
            var items = rows.OfType<JObject>().Select(r => new Podcast {
                Id = (long?)r["id"] ?? 0, Name = (string)r["name"] ?? "",
                Host = (string)(r["dj"] as JObject)?["nickname"] ?? "网易云播客",
                CoverUrl = (string)r["picUrl"], Count = (int?)r["programCount"] ?? 0
            }).Where(r => r.Id > 0).ToList();
            return new SearchPage<Podcast> { Items = items, Limit = limit, Offset = offset,
                Total = items.Count == 0 ? offset : (int?)result?["djRadiosCount"] ?? (int?)result?["djRadioCount"] ?? offset + items.Count };
        }

        public async Task<SearchPage<Track>> GetEpisodesAsync(Podcast podcast, int limit = 30, int offset = 0, CancellationToken ct = default(CancellationToken))
        {
            if (podcast == null) throw new ArgumentNullException(nameof(podcast));
            if (limit < 1 || limit > 100 || offset < 0) throw new ArgumentOutOfRangeException();
            var response = await RequestAsync("dj/program/byradio", Data("radioId", ValidId(podcast.Id),
                "asc", false, "limit", limit, "offset", offset), ct).ConfigureAwait(false);
            var rows = response["programs"] as JArray ?? new JArray();
            var tracks = new List<Track>();
            foreach (var p in rows.OfType<JObject>())
            {
                var song = p["mainSong"] as JObject;
                var id = (long?)song?["id"] ?? (long?)p["mainTrackId"] ?? 0;
                if (id <= 0) continue;
                var track = new Track {
                    Id = id, Name = (string)p["name"] ?? (string)song?["name"] ?? podcast.Name,
                    DurationMs = (int?)p["duration"] ?? (int?)song?["duration"] ?? 0,
                    Album = new Album { Name = podcast.Name, CoverUrl = (string)p["coverUrl"] ?? podcast.CoverUrl }
                };
                track.Artists.Add(new Artist { Name = (string)(p["dj"] as JObject)?["nickname"] ?? podcast.Host });
                tracks.Add(track);
            }
            // Advance past inaccessible episodes too, without replaying the last page.
            var count = (int?)response["count"] ?? podcast.Count;
            bool more = rows.Count > 0 && ((bool?)response["more"] ?? offset + rows.Count < count);
            return new SearchPage<Track> { Items = tracks, Offset = offset, Limit = rows.Count,
                Total = offset + tracks.Count + (more ? Math.Max(1, count - offset - rows.Count) : 0) };
        }
    }
}
