using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vistara.Photos;

/// One JSON object per line. The texts for the codes are in texts/, under photos.*.
sealed class Report(TextWriter output)
{
    static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    (string step, double done) last = ("", 0);

    /// Done is the share of this step, 0 to 1. Photos is how many it goes through, if it takes them one by one.
    public void Step(string step, double done, int? photos = null)
    {
        lock (output)
        {
            done = Math.Round(Math.Clamp(done, 0, 1), 2);
            if (last.step == step && done <= last.done)
                return;
            last = (step, done);
            Line(new { step, done, photo = photos == null ? (int?)null : Math.Clamp((int)Math.Ceiling(done * photos.Value), 1, photos.Value), photos });
        }
    }

    public void Failed(string reason, string? detail = null) => Line(new { result = "failed", reason, detail });

    public void Line(object line)
    {
        lock (output)
        {
            output.WriteLine(JsonSerializer.Serialize(line, Options));
            output.Flush();
        }
    }
}

/// Stops the reconstruction. The code is all that is shown, so no path and no place gets out.
sealed class Problem(string reason, string? detail = null) : Exception(reason)
{
    public string Reason => Message;
    public string? Detail => detail;
}
