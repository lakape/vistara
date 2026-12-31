using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UIElements;
using Vistara.App;
using Vistara.Core;

namespace Vistara.Studio
{
    /// The card that plans the flight of a drone around the house.
    public sealed partial class Interface
    {
        Flight? flight;
        /// DJI Fly only finds the file again under the name it gave it.
        string flightFile = "";
        double? tallest;
        bool isFlightSaved;

        static string Flights => Path.Combine(StudioApp.Projects, "Drone");

        void OpenFlight(string file)
        {
            try
            {
                using var from = File.OpenRead(file);
                (flight, tallest, isFlightSaved) = (Flight.Read(from), null, false);
                // A browser or the Explorer may have added a number to the copy.
                flightFile = (Regex.Match(Path.GetFileName(file), "^[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}") is { Success: true } id ? id.Value : Path.GetFileNameWithoutExtension(file)) + ".kmz";
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException)
            {
                Say("flight.unknown");
            }
        }

        void DrawFlight(VisualElement card)
        {
            if (flight == null)
            {
                foreach (var key in new[] { "flight.what", "flight.mark", "flight.fetch" })
                    card.Add(new Label(Texts.Get(key)));
                Button(card, "flight.open", () => Browse(Window.Mission, Path.Combine(Home, "Downloads"))).AddToClassList("main");
                Button(card, "scan.close", () => window = Window.None);
                return;
            }
            var stops = tallest is { } metres ? flight.Stops(metres) : null;
            if (isFlightSaved && stops != null)
            {
                card.Add(new Label(Texts.Get("flight.saved")));
                card.Add(new Label(Texts.Get("flight.back")));
                card.Add(new Label(Texts.Get("flight.fly", ("height", Texts.Show(Math.Ceiling(stops[0].Height))))));
                card.Add(new Label(Texts.Get("flight.photos")));
                card.Add(new Label(Texts.Get("flight.careful")));
                Button(card, "flight.folder", () => Application.OpenURL(new Uri(Flights).AbsoluteUri));
                Button(card, "settings.done", () => window = Window.None).AddToClassList("main");
                return;
            }
            if (stops != null)
                card.Add(new FlightPicture(flight, stops));
            card.Add(new Label(Texts.Get("flight.tall.help", ("reach", Texts.Show(Math.Ceiling(flight.Reach + 5))))));
            Entered(Field(card, "flight.tall", tallest is { } tall ? Texts.Show(tall) : ""), text =>
            {
                if (!Flight.TryReadHeight(text, Texts.Units, out var value))
                    return false;
                tallest = value;
                return true;
            });
            if (stops != null)
                card.Add(new Label(Texts.Get("flight.about", ("photos", stops.Count(s => s.Photo).ToString(Texts.Culture)), ("minutes", Math.Ceiling(Flight.Time(stops).TotalMinutes).ToString(Texts.Culture)),
                    ("low", Texts.Show(Math.Round(stops[0].Height))), ("high", Texts.Show(Math.Round(stops[^1].Height))), ("reach", Texts.Show(Math.Round(flight.Reach))))));
            else if (tallest != null)
                card.Add(new Label(Texts.Get("flight.impossible")));
            var row = Add(card, "row");
            Button(row, "scan.close", () => window = Window.None);
            var save = Button(row, "flight.save", () => SaveFlight(stops!));
            save.AddToClassList("main");
            save.SetEnabled(stops != null);
        }

        void SaveFlight(IReadOnlyList<FlightStop> stops)
        {
            try
            {
                Directory.CreateDirectory(Flights);
                using var data = new MemoryStream();
                flight!.Write(stops, data);
                File.WriteAllBytes(Path.Combine(Flights, flightFile), data.ToArray());
                (isFlightSaved, changed) = (true, true);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Say("flight.save.failed");
            }
        }

        /// The flight from above, north at the top.
        sealed class FlightPicture : VisualElement
        {
            public FlightPicture(Flight flight, IReadOnlyList<FlightStop> stops)
            {
                AddToClassList("photo");
                AddToClassList("sheet");
                generateVisualContent += context =>
                {
                    var pen = context.painter2D;
                    var middle = contentRect.size / 2;
                    var scale = (Mathf.Min(middle.x, middle.y) - 10) / (float)flight.Reach;
                    Vector2 At(FlightStop stop) => middle + new Vector2((float)stop.X, -(float)stop.Y) * scale;
                    pen.fillColor = new Color(0.86f, 0.9f, 0.84f);
                    pen.BeginPath();
                    pen.Arc(middle, (float)flight.Radius * scale, 0, 360);
                    pen.Fill();
                    (pen.strokeColor, pen.lineWidth) = (new Color(0.29f, 0.56f, 0.85f, 0.6f), 1.5f);
                    pen.BeginPath();
                    pen.MoveTo(At(stops[0]));
                    foreach (var stop in stops.Skip(1))
                        pen.LineTo(At(stop));
                    pen.Stroke();
                    pen.fillColor = new Color(0.13f, 0.36f, 0.63f);
                    foreach (var stop in stops.Where(s => s.Photo))
                    {
                        pen.BeginPath();
                        pen.Arc(At(stop), 2.5f, 0, 360);
                        pen.Fill();
                    }
                };
            }
        }
    }
}