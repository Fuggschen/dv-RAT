using System.Collections.Generic;
using System.Linq;
using DV.Booklets;
using UnityEngine;
using UnityEngine.UI;

namespace DVRAT
{
    /// <summary>The nearest station's tracks as bars grouped by sub-yard. A tap on a track lists its cars, a tap on a car shows its job.</summary>
    public class TracksWidget : IPageWidget, IBackStep
    {
        private const float RowHeight = 22f;
        private const float IdWidth = 80f;
        // Wide enough for "1250/1250 m".
        private const float FreeWidth = 100f;
        private const float LegendHeight = 20f;
        private const float SwatchSize = 12f;
        private const float SwatchSpacing = 6f;
        // Space between legend entries.
        private const float LegendSpacing = 16f;
        // Share of the bar's height the cars fill.
        private const float CarHeight = 0.6f;
        private const float CarGap = 1f;

        // Taller than track rows because each car row is a tap target.
        private const float CarRowHeight = 28f;
        private const float JobIdWidth = 85f;
        private const float JobTypeWidth = 35f;

        private PagedList _list;

        // Open track, job and the station the track was opened at. Kept in the view state so every tablet copy
        // shows the same, and they stay open on other pages. A missing key shows the level above.
        private const string TrackKey = "track";
        private const string JobKey = "job";
        private const string StationKey = "station";
        // How cars are colored. Missing for the standard colors by kind.
        private const string ColorsKey = "colors";
        private const string ByDestination = "destination", ByType = "type", Combined = "combined";

        /// <summary>Tablet setting for how Combined draws a car: "strip", "ring" or "diagonal".</summary>
        public const string CombinedSetting = "combinedColors";
        private enum CombinedStyle { Strip, Ring, Diagonal }
        private CombinedStyle _style;

        // Strip: height of the job type's strip along the bottom of the destination's box.
        private const float TypeStrip = 2f;
        // Ring: width of the job type's ring around the destination's box, which sits inside a black line.
        private const float TypeRing = 2f;

        // How a legend swatch is drawn: the part of a car's box its color takes in the Combined style.
        private enum Swatch { Full, Strip, Outline, Upper, Lower }
        private Dictionary<string, string> _state = new Dictionary<string, string>();
        // What Build showed. Track and job views show only at the station they were opened at.
        private bool _showsTrack, _showsJob;

        private string Get(string key) => _state.TryGetValue(key, out string value) ? value : null;

        private string Mode => Get(ColorsKey);

        private Text _summary;
        private RectTransform _bar;
        private RectTransform _legend;
        // The entries the legend shows, to redraw it only when they change.
        private string _legendShown;

        private JobView _jobView;

        public void Build(RectTransform parent, PageContext context, string pageId, int? rows)
        {
            _list = null;
            _jobView = null;
            _legend = null;
            _legendShown = null;
            _state = context.View(pageId) ?? new Dictionary<string, string>();
            bool atStation = AtOpenedStation(context);
            _showsJob = atStation && Get(JobKey) != null;
            _showsTrack = atStation && !_showsJob && Get(TrackKey) != null;
            if (_showsJob)
            {
                _jobView = new JobView(parent, rows, _state, Get(JobKey));
                return;
            }
            if (_showsTrack)
            {
                BuildTrack(parent, rows);
                return;
            }
            _legend = UIFactory.Column(parent, 2, "Legend");
            ColumnHeaders(parent);
            _list = new PagedList(parent, rows ?? 0, "No station tracks nearby.", RowHeight, _state, "tracks");
        }

        // With no nearest station the open view stays, so gaps in the data do not close it.
        private bool AtOpenedStation(PageContext context)
        {
            string station = context.World?.NearestStationId;
            return station == null || station == Get(StationKey);
        }

        public void Refresh(PageContext context)
        {
            _style = Style(context);
            // At another station they stay open for players still at the first one.
            bool atStation = AtOpenedStation(context);
            if ((_showsTrack || _showsJob) && !atStation || !(_showsTrack || _showsJob) && atStation && Get(TrackKey) != null)
            {
                context.Rebuild();
                return;
            }

            if (_showsJob)
                _jobView.Refresh(Get(JobKey));
            else if (_showsTrack)
                RefreshTrack(context);
            else
                RefreshTracks(context);
        }

        public bool CanGoBack => _showsJob || _showsTrack;

        public void GoBack(PageContext context)
        {
            if (_showsJob)
                _state.Remove(JobKey);
            else
            {
                _state.Remove(TrackKey);
                _state.Remove(StationKey);
            }
            context.Rebuild();
        }

        public IEnumerable<SoftKey> SoftKeys(PageContext context)
        {
            if (_jobView == null)
            {
                yield return ModeKey("Standard", null, context);
                yield return ModeKey("By\nDestination", ByDestination, context);
                yield return ModeKey("By\nType", ByType, context);
                yield return ModeKey("Combined", Combined, context);
            }
            var keys = _jobView != null ? _jobView.SoftKeys() : _list?.SoftKeys() ?? Enumerable.Empty<SoftKey>();
            foreach (var key in keys)
                yield return key;
        }

        // The key of the mode shown is disabled.
        private SoftKey ModeKey(string label, string mode, PageContext context) =>
            new SoftKey(label, Get(ColorsKey) == mode ? (System.Action)null : () =>
            {
                if (mode == null)
                    _state.Remove(ColorsKey);
                else
                    _state[ColorsKey] = mode;
                context.Rebuild();
            });

        private static CombinedStyle Style(PageContext context)
        {
            switch (context.Tablet?.Session.Setting(CombinedSetting))
            {
                case "ring": return CombinedStyle.Ring;
                case "diagonal": return CombinedStyle.Diagonal;
                default: return CombinedStyle.Strip;
            }
        }

        private static TrackSpace Track(PageContext context, string id) =>
            context.World?.StationTracks.FirstOrDefault(t => t.Id == id);

        #region All tracks

        private void RefreshTracks(PageContext context)
        {
            var tracks = context.World?.StationTracks ?? new List<TrackSpace>();
            RefreshLegend(tracks.SelectMany(t => t.Cars));
            var groups = tracks
                .GroupBy(t => t.Group)
                .OrderBy(g => g.Key, NaturalOrder.Instance)
                .Select(g => (IReadOnlyList<System.Action<IRowCells>>)
                    new System.Action<IRowCells>[] { cells => GroupHeading(cells, g.Key) }
                    .Concat(g.Select(t => (System.Action<IRowCells>)(cells => TrackRow(cells, t, context))))
                    .ToList());
            _list.SetGroups(groups);
        }

        private static void GroupHeading(IRowCells cells, string group)
        {
            string text = string.IsNullOrEmpty(group) ? "Other tracks" : $"Sub-yard {group}";
            cells.Label(text, color: Theme.Highlight, anchor: TextAnchor.LowerLeft, style: FontStyle.Bold);
        }

        private void TrackRow(IRowCells cells, TrackSpace track, PageContext context)
        {
            string id = track.Id;
            string mode = Mode;
            var style = _style;
            cells.Clickable(() =>
            {
                _state[TrackKey] = id;
                _state[StationKey] = context.World?.NearestStationId;
                context.Rebuild();
            });
            cells.Label(track.Id, IdWidth, size: Theme.FontSmall, color: Theme.Text);
            // Tenth of a metre is the bar's resolution, finer would redraw for nothing.
            cells.Custom($"{track.RailLength:F1}|{style}|" + string.Join(",", track.Cars.Select(c =>
                $"{c.From:F1}-{c.To:F1}:{ColorUtility.ToHtmlStringRGBA(BarColor(c, mode))}"
                + (InnerColor(c, mode) is Color inner ? "/" + ColorUtility.ToHtmlStringRGBA(inner) : ""))), row =>
            {
                var bar = UIFactory.Rect("Track", row);
                UIFactory.Width(bar, 0, 1);
                DrawCars(bar, track, mode, style);
            });
            cells.Label($"{track.Length:F0}/{track.Free:F0} m", FreeWidth, size: Theme.FontSmall, color: Theme.TextDim,
                anchor: TextAnchor.MiddleRight);
        }

        private static void ColumnHeaders(Transform parent)
        {
            var row = UIFactory.Row(parent, RowHeight, name: "Headers");
            UIFactory.Width(UIFactory.Label(row, "Track", Theme.FontSmall, Theme.TextDim), IdWidth);
            UIFactory.Width(UIFactory.Label(row, "Cars", Theme.FontSmall, Theme.TextDim), 0, 1);
            UIFactory.Width(UIFactory.Label(row, "Total/free", Theme.FontSmall, Theme.TextDim, TextAnchor.MiddleRight), FreeWidth);
        }

        /// <summary>Draws <paramref name="track"/> into <paramref name="bar"/>, replacing earlier drawing.</summary>
        private static void DrawCars(RectTransform bar, TrackSpace track, string mode, CombinedStyle style)
        {
            var rail = bar.GetComponent<Image>();
            if (rail == null)
                rail = bar.gameObject.AddComponent<Image>();
            rail.color = Theme.Panel;
            rail.raycastTarget = false;
            Clear(bar);
            if (track.RailLength > 0f)
                foreach (var car in track.Cars)
                    Car(bar, car, track.RailLength, BarColor(car, mode), InnerColor(car, mode), style);
        }

        private static void Clear(RectTransform rect)
        {
            for (int i = rect.childCount - 1; i >= 0; i--)
            {
                var child = rect.GetChild(i).gameObject;
                child.SetActive(false);
                Object.Destroy(child);
            }
        }

        /// <param name="color">The job type's color in Combined.</param>
        /// <param name="inner">Combined: the destination's color.</param>
        private static void Car(RectTransform bar, TrackCar car, float railLength, Color color, Color? inner, CombinedStyle style)
        {
            const float margin = (1f - CarHeight) / 2f;
            var rect = UIFactory.Rect("Car", bar);
            rect.anchorMin = new Vector2(Mathf.Clamp01(car.From / railLength), margin);
            rect.anchorMax = new Vector2(Mathf.Clamp01(car.To / railLength), 1f - margin);
            rect.offsetMin = new Vector2(CarGap, 0f);
            rect.offsetMax = new Vector2(-CarGap, 0f);
            if (!(inner is Color destination))
            {
                Fill(rect, color);
                return;
            }
            switch (style)
            {
                case CombinedStyle.Ring:
                    Fill(rect, color);
                    Inset(rect, TypeRing, Color.black);
                    Inset(rect, TypeRing + 1f, destination);
                    break;
                case CombinedStyle.Diagonal:
                    Diagonal(rect, color, destination);
                    break;
                default:
                    Fill(rect, destination);
                    BottomStrip(rect, color);
                    break;
            }
        }

        private static void Fill(RectTransform rect, Color color)
        {
            var image = rect.gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
        }

        private static void BottomStrip(RectTransform parent, Color color)
        {
            var rect = UIFactory.Rect("Strip", parent);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = new Vector2(1f, 0f);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = new Vector2(0f, TypeStrip);
            Fill(rect, color);
        }

        private static void Inset(RectTransform parent, float inset, Color color)
        {
            var rect = UIFactory.Rect("Inset", parent);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(inset, inset);
            rect.offsetMax = new Vector2(-inset, -inset);
            Fill(rect, color);
        }

        /// <summary><paramref name="upper"/> above the cut from the bottom-left to the top-right corner.</summary>
        private static void Diagonal(RectTransform rect, Color upper, Color lower)
        {
            var split = rect.gameObject.AddComponent<DiagonalSplit>();
            split.SetColors(upper, lower);
            split.raycastTarget = false;
        }

        private static Color BarColor(TrackCar car, string mode) => ColorOf(car, mode) ?? Theme.TextDim;

        /// <summary>Combined only: the destination's color for a car with a job.</summary>
        private static Color? InnerColor(TrackCar car, string mode) =>
            mode == Combined && !car.IsLoco ? DestinationColor(car.DestinationId) : null;

        /// <summary>Null for a plain car: without a job, or without a color in <paramref name="mode"/>.</summary>
        private static Color? ColorOf(TrackCar car, string mode)
        {
            if (mode == null)
            {
                switch (car.Kind)
                {
                    case TrackCarKind.Train: return Theme.Highlight;
                    case TrackCarKind.Planned: return Theme.Done;
                    case TrackCarKind.Loco: return Theme.Accent;
                    default: return null;
                }
            }
            if (car.IsLoco) return Theme.Accent;
            return mode == ByDestination ? DestinationColor(car.DestinationId) : TypeColor(car.JobTypeShort);
        }

        /// <summary>The colors of the job booklet's cover.</summary>
        private static Color? TypeColor(string type)
        {
            switch (type)
            {
                case "FH": return C.HAUL_JOB_TYPE_COLOR;
                case "LH": return C.EMPTY_HAUL_JOB_TYPE_COLOR;
                case "SL": return C.SHUNTING_LOAD_JOB_TYPE_COLOR;
                case "SU": return C.SHUNTING_UNLOAD_JOB_TYPE_COLOR;
                // Copied from Passenger Jobs, which may not be installed.
                case "PE": return new Color32(96, 165, 215, 255);
                case "PR": return new Color32(151, 121, 210, 255);
                default: return null;
            }
        }

        // Legend order. Shunting load and unload share the booklet's red.
        private static readonly (string[] types, string text)[] TypeEntries =
        {
            (new[] { "FH" }, "FH"),
            (new[] { "LH" }, "LH"),
            (new[] { "SL", "SU" }, "SL/SU"),
            (new[] { "PE" }, "PE"),
            (new[] { "PR" }, "PR"),
        };

        // Passenger Jobs' rural stops are no stations of the game and have no color of their own.
        private static Color? DestinationColor(string yardId) =>
            yardId == null ? (Color?)null : StationColor(yardId) ?? Theme.Text;

        // Filled on first use. Stays empty, and is tried again, while no stations are loaded.
        private static readonly Dictionary<string, Color> StationColors = new Dictionary<string, Color>();

        private static Color? StationColor(string yardId)
        {
            if (StationColors.Count == 0)
                foreach (var station in StationController.allStations.Where(s => s?.stationInfo != null))
                    StationColors[station.stationInfo.YardID] = station.stationInfo.StationColor;
            return StationColors.TryGetValue(yardId, out var color) ? color : (Color?)null;
        }

        private void RefreshLegend(IEnumerable<TrackCar> cars)
        {
            var entries = LegendEntries(cars, Mode, _style);
            // The width is 0 until the first layout, so the legend is laid out again once it is known.
            float width = _legend.rect.width;
            string shown = $"{width:F0}|" + string.Join("|", entries.Select(e => ColorUtility.ToHtmlStringRGBA(e.color) + e.swatch + e.text));
            if (shown == _legendShown) return;
            _legendShown = shown;
            Clear(_legend);
            // Entries that do not fit go on a new row. The list below gets the height that is left.
            var row = LegendRow();
            float used = 0f;
            foreach (var (color, text, swatch) in entries)
            {
                var entry = Entry(row, color, text, swatch);
                float entryWidth = entry.GetComponent<LayoutElement>().preferredWidth;
                if (used > 0f && width > 0f && used + entryWidth > width)
                {
                    row = LegendRow();
                    entry.SetParent(row, false);
                    used = 0f;
                }
                used += entryWidth + LegendSpacing;
            }
        }

        private RectTransform LegendRow() => UIFactory.Row(_legend, LegendHeight, LegendSpacing, "Legend row");

        /// <summary>
        /// In the color modes only the destinations and job types of the cars shown.
        /// In Combined the swatches take the part of a car's box their color takes in <paramref name="style"/>.
        /// </summary>
        private static List<(Color color, string text, Swatch swatch)> LegendEntries(IEnumerable<TrackCar> cars, string mode,
            CombinedStyle style)
        {
            var entries = new List<(Color color, string text, Swatch swatch)>();
            var typeSwatch = mode != Combined ? Swatch.Full
                : style == CombinedStyle.Ring ? Swatch.Outline
                : style == CombinedStyle.Diagonal ? Swatch.Upper
                : Swatch.Strip;
            var destinationSwatch = mode == Combined && style == CombinedStyle.Diagonal ? Swatch.Lower : Swatch.Full;
            if (mode == null)
            {
                entries.Add((Theme.Highlight, "Your train", Swatch.Full));
                entries.Add((Theme.Done, "Planned jobs", Swatch.Full));
                entries.Add((Theme.Accent, "Other locos", Swatch.Full));
                entries.Add((Theme.TextDim, "Other cars", Swatch.Full));
            }
            else
            {
                var jobCars = cars.Where(c => !c.IsLoco).ToList();
                if (mode != ByDestination)
                {
                    foreach (var (types, text) in TypeEntries)
                        if (jobCars.Any(c => types.Contains(c.JobTypeShort)))
                            entries.Add((TypeColor(types[0]).Value, text, typeSwatch));
                }
                if (mode != ByType)
                {
                    var ids = jobCars.Select(c => c.DestinationId).Where(id => id != null).Distinct()
                        .OrderBy(id => id, NaturalOrder.Instance).ToList();
                    foreach (string id in ids)
                        if (StationColor(id) is Color color)
                            entries.Add((color, id, destinationSwatch));
                    if (ids.Any(id => StationColor(id) == null))
                        entries.Add((Theme.Text, "Rural stops", destinationSwatch));
                }
                entries.Add((Theme.Accent, "Locos", Swatch.Full));
                entries.Add((Theme.TextDim, "No job", Swatch.Full));
            }
            entries.Add((Theme.Panel, "Free", Swatch.Full));
            return entries;
        }

        private static RectTransform Entry(RectTransform row, Color color, string text, Swatch shape)
        {
            var entry = UIFactory.Row(row, LegendHeight, SwatchSpacing, "Entry");
            var cell = UIFactory.Rect("Swatch", entry);
            UIFactory.Width(cell, SwatchSize);
            var swatch = UIFactory.Rect("Color", cell);
            swatch.anchorMin = swatch.anchorMax = new Vector2(0.5f, 0.5f);
            swatch.sizeDelta = new Vector2(SwatchSize, SwatchSize);
            switch (shape)
            {
                case Swatch.Strip:
                    BottomStrip(swatch, color);
                    break;
                case Swatch.Outline:
                    Fill(swatch, color);
                    Inset(swatch, TypeRing, Theme.Background);
                    break;
                case Swatch.Upper:
                    Diagonal(swatch, color, Theme.Background);
                    break;
                case Swatch.Lower:
                    Diagonal(swatch, Theme.Background, color);
                    break;
                default:
                    Fill(swatch, color);
                    break;
            }

            var label = UIFactory.Label(entry, text, Theme.FontSmall, Theme.Text);
            UIFactory.Width(label, label.preferredWidth);
            return UIFactory.Width(entry, SwatchSize + SwatchSpacing + label.preferredWidth);
        }

        #endregion

        #region One track

        private void BuildTrack(RectTransform parent, int? rows)
        {
            var title = UIFactory.Row(parent, RowHeight, name: "Title");
            UIFactory.Width(UIFactory.Label(title, $"Track {Get(TrackKey)}", Theme.FontBody, Theme.Highlight, TextAnchor.MiddleLeft, FontStyle.Bold), 0, 1);
            _summary = UIFactory.Width(UIFactory.Label(title, "", Theme.FontSmall, Theme.TextDim, TextAnchor.MiddleRight), 0, 1);

            var barRow = UIFactory.Row(parent, RowHeight, name: "Bar");
            _bar = UIFactory.Rect("Track", barRow);
            UIFactory.Width(_bar, 0, 1);

            var headers = UIFactory.Row(parent, RowHeight, name: "Headers");
            UIFactory.Cell(headers, "Car", IdWidth, Theme.TextDim);
            UIFactory.Cell(headers, "Type", 0, Theme.TextDim);
            UIFactory.Cell(headers, "Cargo", 0, Theme.TextDim);
            UIFactory.Cell(headers, "Job", JobIdWidth, Theme.TextDim);
            UIFactory.Cell(headers, "", JobTypeWidth, Theme.TextDim);
            UIFactory.Cell(headers, "To", IdWidth, Theme.TextDim);
            UIFactory.Cell(headers, "Next task", 0, Theme.TextDim);
            _list = new PagedList(parent, rows ?? 0, "No cars on this track.", CarRowHeight, _state, "cars", Get(TrackKey));
        }

        private void RefreshTrack(PageContext context)
        {
            var track = Track(context, Get(TrackKey));
            if (track == null)
            {
                _summary.text = "Not at the shown station";
                _list.SetRows(new List<TrackCar>(), (cells, car) => { });
                return;
            }

            _summary.text = $"{Format.Count(track.Cars.Count, "car")}  |  {track.Length:F0} m, {track.Free:F0} m free";
            DrawCars(_bar, track, Mode, _style);
            var jobs = track.Cars.Select(c => c.JobId).Where(id => id != null).Distinct()
                .ToDictionary(id => id, id => WorldDataProvider.FindJob(id, out _));
            _list.SetRows(track.Cars, (cells, car) => CarRow(cells, car, car.JobId != null ? jobs[car.JobId] : null, context));
        }

        private void CarRow(IRowCells cells, TrackCar car, JobInfo job, PageContext context)
        {
            if (job != null)
            {
                string id = job.JobId;
                cells.Clickable(() =>
                {
                    _state[JobKey] = id;
                    context.Rebuild();
                });
            }
            // Null when all the car's tasks are done.
            var jobCar = job?.Cars.FirstOrDefault(c => c.Id == car.Id);
            cells.Cell(car.Id, IdWidth, ColorOf(car, Mode) ?? Theme.Text);
            cells.Cell(car.Name ?? "", 0, Theme.Text);
            cells.Cell(car.Cargo ?? "Empty", 0, car.Cargo != null ? Theme.Text : Theme.TextDim);
            cells.Cell(job?.JobId ?? "No job", JobIdWidth, job == null ? Theme.TextDim : job.IsActive ? Theme.Done : Theme.Text);
            cells.Cell(job?.JobTypeShort ?? "", JobTypeWidth, Theme.Text);
            cells.Cell(job == null ? "" : jobCar?.FinalTrack ?? job.DestinationTrackId ?? "", IdWidth, Theme.Text);
            cells.Cell(job == null ? "" : jobCar?.NextTask ?? "Done", 0, Theme.Text);
        }

        #endregion
    }
}
