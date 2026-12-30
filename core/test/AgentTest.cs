using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Newtonsoft.Json.Linq;
using Vistara.Core;
using Vistara.Core.Agent;
using Xunit;

public sealed class AgentTest
{
    /// The Studio without a window.
    sealed class Studio : IAgentStudio
    {
        readonly History history = new();
        public Dictionary<string, byte[]> Models { get; } = [];
        public Project? Open { get; set; }
        public bool Do(Edit edit)
        {
            Open = Open!.Apply(edit);
            history.Add(edit);
            return true;
        }
        public bool Undo() => Turn(history.Undo(Open!));
        public bool Redo() => Turn(history.Redo(Open!));
        bool Turn(Edit? edit)
        {
            Open = edit == null ? Open : Open!.Apply(edit);
            return edit != null;
        }
        public IReadOnlyList<string> Projects => ["Flat"];
        public Task OpenProject(string name) => throw new FormatException("There is no such project.");
        public Task CreateProject(string name)
        {
            Open = new Project { Name = name };
            return Task.CompletedTask;
        }
        public Task Import(string file, int page, bool asStorey, bool below) => throw new NotSupportedException();
        public Task<(string, Vec3)> KeepModel(byte[] glb)
        {
            var name = new string((char)('a' + Models.Count), 64) + ".glb";
            Models[name] = glb;
            return Task.FromResult((name, new Vec3(2, 0.8, 0.9)));
        }
        public Task<(string, string)> KeepPhoto(string file, Vec3 size) => throw new NotSupportedException();
        public bool CanShape => false;
        public void Shape(string id) => throw new NotSupportedException();
        public Task<byte[]> Look(Sight sight, int storey, Vec3 from, Vec3 to) => Task.FromResult(new byte[] { 0x89, 1, 2 });
    }

    static async Task<string> Use(AgentTools tools, string name, string arguments, bool works = true)
    {
        var answer = await tools.Run(name, JObject.Parse(arguments));
        Assert.True(answer.IsError != works, answer.Text);
        return answer.Text;
    }

    [Fact]
    public async Task An_assistant_builds_a_flat()
    {
        var studio = new Studio();
        var tools = new AgentTools(studio);
        Assert.Contains("No project is open", await Use(tools, "get_home", "{}", false));
        await Use(tools, "create_project", "{'name':'Flat'}");
        await Use(tools, "add_room", "{'name':'Living','x':0,'z':0,'width':5,'depth':4}");
        await Use(tools, "add_room", "{'name':'Hall','x':5.12,'z':0,'width':2,'depth':4,'height':2.4}");
        Assert.Contains("covers", await Use(tools, "add_room", "{'name':'Wrong','x':1,'z':1,'width':2,'depth':2}"));
        await Use(tools, "undo", "{}");
        Assert.Equal(2, studio.Open!.Rooms.Count);

        // The door is in both rooms, on the right side of the first one.
        await Use(tools, "set_opening", "{'room':'living','wall':1,'kind':'door','offset':1,'hinge':'end'}");
        Room Living() => studio.Open.Rooms.Single(r => r.Name == "Living");
        Room Hall() => studio.Open.Rooms.Single(r => r.Name == "Hall");
        var door = Assert.Single(Living().Walls[1].Openings);
        Assert.Equal((1, 0.9, Hinge.End, true), (Math.Round(door.Offset, 6), Math.Round(door.Width, 6), door.Hinge, door.OpensInward));
        Assert.False(Assert.Single(Hall().Walls[3].Openings).OpensInward);
        await Use(tools, "set_opening", "{'room':'Living','wall':1,'opening':0,'offset':2,'width':1,'opens_inward':false}");
        Assert.Equal((2, 1, false), (Math.Round(Living().Walls[1].Openings[0].Offset, 6), Living().Walls[1].Openings[0].Width, Living().Walls[1].Openings[0].OpensInward));
        // From the other end of the same wall.
        Assert.Equal((1, 1, true), (Math.Round(Hall().Walls[3].Openings[0].Offset, 6), Hall().Walls[3].Openings[0].Width, Hall().Walls[3].Openings[0].OpensInward));

        // The hall gives way, and the wall between them stays as thick. What is in the walls beside it stays where it is.
        await Use(tools, "set_opening", "{'room':'Living','wall':2,'kind':'window','offset':1}");
        await Use(tools, "set_opening", "{'room':'Hall','wall':0,'kind':'window','offset':0.6,'width':1}");
        await Use(tools, "move_wall", "{'room':'Living','wall':1,'by':0.5}");
        Assert.Equal((22, 6), (Math.Round(Tracing.Area(Living().Floor), 6), Math.Round(Tracing.Area(Hall().Floor), 6)));
        Assert.Equal((1.5, 0.1), (Math.Round(Living().Walls[2].Openings[0].Offset, 6), Math.Round(Hall().Walls[0].Openings[0].Offset, 6)));
        Assert.Contains("shape", await Use(tools, "move_wall", "{'room':'Living','wall':1,'by':3}", false));

        // Its back to the upper wall, and its front looks down.
        var added = await Use(tools, "add_furniture", "{'name':'Sofa','category':'sofa','room':'Living','wall':0,'width':2.2,'parts':[{'shape':'box','x':0,'y':0,'z':0,'width':2,'height':0.4,'depth':0.9,'color':'#336699'},{'shape':'cushion','x':0,'y':0.4,'z':-0.3,'width':2,'height':0.4,'depth':0.3,'color':'#ffffff'}]}");
        var sofa = Assert.Single(studio.Open.Furniture);
        Assert.Contains("\"turn\":0.0", added);
        Assert.Equal((2.2, 0.88, 0.99), (sofa.Size.X, Math.Round(sofa.Size.Y, 6), Math.Round(sofa.Size.Z, 6)));
        Assert.Equal((2.75, 0.44, 0.515), (Math.Round(sofa.Position.X, 6), Math.Round(sofa.Position.Y, 6), Math.Round(sofa.Position.Z, 6)));
        Assert.True(new ModelFile(studio.Models.Values.Single()).NamesItsScene);
        // In front of the door.
        Assert.Contains("New problems", await Use(tools, "change_furniture", $"{{'id':'{sofa.Id}','room':'Living','wall':1,'along':2.4}}"));
        Assert.Contains("\"turn\":90.0", await Use(tools, "get_home", "{}"));
        await Use(tools, "undo", "{}");
        Assert.Equal(sofa, studio.Open.Furniture.Single());

        await Use(tools, "paint", "{'room':'Living','area':'walls','color':'#a9b8a0'}");
        await Use(tools, "paint", "{'room':'Living','area':'floor','pattern':'planks','piece_width':0.2}");
        await Use(tools, "paint", "{'room':'Living','area':'floor','color':'red'}", false);
        await Use(tools, "set_lamp", "{'room':'Living'}");
        Assert.Contains("no storey above", await Use(tools, "add_stairs", "{'room':'Living','x':2,'z':2}", false));
        await Use(tools, "add_room", "{'name':'Loft','x':0,'z':0,'width':5,'depth':4,'level':2.8}");
        Assert.Contains("\"stairs\":\"back_left\"", await Use(tools, "add_stairs", "{'room':'Living','x':2,'z':2,'turn':90,'shape':'back_left'}"));
        Assert.Equal(2.8, studio.Open!.Furniture[^1].Size.Y, 9);
        await Use(tools, "undo", "{'steps':2}");
        await Use(tools, "set_daylight", "{'time':'18:30','date':'2026-12-24'}");
        await Use(tools, "add_note", "{'text':'Measure this','room':'Hall'}");
        var home = JObject.Parse(await Use(tools, "get_home", "{}"));
        Assert.Equal(("planks #b98f63", "#a9b8a0", "right"), ((string)home["rooms"]![0]!["floor"]!, (string)home["rooms"]![0]!["walls"]![2]!["look"]!, (string)home["rooms"]![0]!["walls"]![1]!["side"]!));
        await Use(tools, "delete", $"{{'ids':['{sofa.Id}','{Hall().Id}']}}");
        Assert.Empty(studio.Open.Furniture);
        Assert.Contains("Nothing was deleted", await Use(tools, "delete", "{'ids':['nothing']}", false));
        Assert.Contains("absolute path", await Use(tools, "add_furniture", "{'name':'Secret','room':'Living','model':'/etc/passwd'}", false));
    }

    [Fact]
    public async Task Only_who_knows_the_key_is_answered()
    {
        var called = 0;
        using var server = new McpServer("secret", (name, _) =>
        {
            called++;
            return name == "breaks" ? throw new InvalidOperationException("broken") : Task.FromResult(new Answer("done", [0x89, 1]));
        }, 45900);
        using var client = new HttpClient();
        async Task<(HttpStatusCode, JObject?)> Send(string body, string? key = "secret", string? origin = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, server.Address) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            request.Headers.Authorization = key == null ? null : new AuthenticationHeaderValue("Bearer", key);
            if (origin != null)
                request.Headers.Add("Origin", origin);
            using var response = await client.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            return (response.StatusCode, text == "" ? null : JObject.Parse(text));
        }
        const string Call = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"look\"}}";
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(Call, null)).Item1);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(Call, "secreT")).Item1);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(Call, origin: "https://example.com")).Item1);
        Assert.Equal(0, called);

        var hello = (await Send("{\"jsonrpc\":\"2.0\",\"id\":0,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\"}}")).Item2!;
        Assert.Equal("2025-03-26", (string)hello["result"]!["protocolVersion"]!);
        Assert.Equal((HttpStatusCode.Accepted, null), await Send("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}"));
        var tools = (JArray)(await Send("{\"jsonrpc\":\"2.0\",\"id\":\"a\",\"method\":\"tools/list\"}")).Item2!["result"]!["tools"]!;
        Assert.True(tools.Count > 20);
        var answer = (await Send(Call)).Item2!["result"]!;
        Assert.Equal(("done", "image/png", false), ((string)answer["content"]![0]!["text"]!, (string)answer["content"]![1]!["mimeType"]!, (bool)answer["isError"]!));
        Assert.True((bool)(await Send(Call.Replace("look", "breaks"))).Item2!["result"]!["isError"]!);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send("{")).Item1);
        Assert.Equal(-32601, (int)(await Send("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"other\"}")).Item2!["error"]!["code"]!);
    }
}
