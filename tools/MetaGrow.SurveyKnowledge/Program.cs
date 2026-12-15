using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MetaGrow.Api.Services;
using MetaGrow.Shared.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

// This command only runs against a separately screened, frozen input pack. It has
// no database credentials in its configuration and never starts an API host.
if (args.Length != 4 || args[0] is not ("check" or "send" or "check-next" or "send-next" or "check-audit" or "send-audit"))
    throw new ArgumentException("Expected mode, pack file, reviewed SHA-256 and new results directory.");
// A separate input contract for the follow-up protects the original study from incompatible reruns.
var audit = args[0].EndsWith("-audit", StringComparison.Ordinal);
var next = audit || args[0].EndsWith("-next", StringComparison.Ordinal);
var bytes = File.ReadAllBytes(args[1]);
if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(args[2], StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("The reviewed inputs have changed.");
using var pack = JsonDocument.Parse(bytes);
var cases = pack.RootElement.EnumerateArray().ToArray();
// Reviews run in two disjoint batches. No target report text enters either batch.
var correction = audit && cases.Length==16;
var newMulti = audit && cases.Length==24;
var split = audit && (cases.Length==40 || correction || newMulti);
var expected = audit ? (newMulti ? 24 : correction ? 16 : split ? 40 : 64) : (next ? 104 : 64);
var bananas = audit ? (newMulti ? 0 : split ? 16 : 20) : (next ? 36 : 20);
if (cases.Length != expected || cases.Count(c => c.GetProperty("family").GetString()=="B") != bananas)
    throw new InvalidDataException("Unexpected sample.");
var slots = new HashSet<string>();
foreach (var row in cases)
{
    var slot = row.GetProperty("slot").GetString()!;
    if (!Regex.IsMatch(slot, @"^[BM][0-9]{2,3}$") || !slots.Add(slot)
        || row.GetProperty("family").GetString() != slot[..1])
        throw new InvalidDataException("Unexpected slot.");
    var payload = row.GetRawText();
    if (next)
    {
        if (audit && (int.Parse(slot[1..])>64)!=split)
            throw new InvalidDataException("Mixed review batches.");
        // Target reports, survey keys, cutoff dates and provenance belong in the private manifest.
        var keys = audit ? new[] {"family","slot","current","drafts"} : new[] {"family","slot","current","history","writing"};
        if (!row.EnumerateObject().Select(p=>p.Name).ToHashSet().SetEquals(keys))
            throw new InvalidDataException("Unexpected comparison fields.");
    }
    if (Regex.IsMatch(payload, @"@|https?:|[0-9]{7}|(?:survey|staff|property|visit)id|/ha|kg/|[0-9]ml\b", RegexOptions.IgnoreCase))
        throw new InvalidDataException($"Scope issue in {slot}.");
}

// Access internal contracts in the same manner as the historical preview, with no production visibility changes.
var api = typeof(OpenAiResponseService).Assembly;
var draft = api.GetType("MetaGrow.Api.Services.MultiCrop.MultiCropAiDraft", true)!;
var contextType = api.GetType("MetaGrow.Api.Models.MultiCropAiContext", true)!;
const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
string Setting(string name) => (string)draft.GetField(name,flags)!.GetRawConstantValue()!;
string Prompt(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Prompts", name + ".txt")).Trim();
var baseline = new[] { Prompt("banana"), Setting("_instructions") };
var revised = new[] { Prompt("banana-revised"), Prompt("multi-revised") };
var schemas = new[] { Prompt("banana-schema"), Setting("_schema") };
var graph = Prompt("graph");
var style = Prompt("style");
var parse = draft.GetMethod("Parse", flags)!;
object Context(JsonElement facts)
{
    // Keep aliases in the validated output. Never restore client names in the analysis files.
    var blocks = facts.EnumerateArray().Select(f=>f.GetProperty("Block").GetString()!)
        .Where(x=>x.StartsWith("[B")).Distinct().ToDictionary(x=>x);
    // The historical multi-crop control predates the banana-only editor section.
    var sections = Enum.GetValues<MultiCropSection>().Where(x => x != MultiCropSection.Observations).Select(x=>(int)x);
    var json = JsonSerializer.Serialize(new { Crop="", Sections=sections, Blocks=blocks, Facts=facts,
        Checks=Array.Empty<string>(), HasPreviousScores=false });
    return JsonSerializer.Deserialize(json,contextType)!;
}
foreach (var test in cases.Where(c=>c.GetProperty("family").GetString()=="M"))
    _ = parse.Invoke(null, [@"{""bullets"":[]}",Context(test.GetProperty("current").GetProperty("Facts"))]);
Console.WriteLine($"Validated {cases.Length} case envelopes.");
if (args[0].StartsWith("check",StringComparison.Ordinal)) return;
var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
config["MetaGrow:OpenAIKey"] = Environment.GetEnvironmentVariable("MetaGrow__OpenAIKey");
config["MetaGrow:OpenAIModel"] = Environment.GetEnvironmentVariable("MetaGrow__OpenAIModel");
var client = new OpenAiResponseService(config, NullLogger<OpenAiResponseService>.Instance);
if (!client.IsConfigured) throw new InvalidOperationException("OpenAI configuration unavailable.");
Directory.CreateDirectory(args[3]);
var completed = 0;
var errors = 0;
// Interleave arms within each case, rotating order. A durable per-job claim prevents silent duplicate paid runs on resume.
var conditions = audit ? 1 : next ? 3 : 4;
var jobs = cases.SelectMany((row,index)=>Enumerable.Range(0,conditions).Select(i=>(row,arm:(index+i)%conditions)));
await Parallel.ForEachAsync(jobs, new ParallelOptions { MaxDegreeOfParallelism=split ? 2 : 4 }, async (job,cancel) =>
{
    var (row,arm)=job;
    var slot=row.GetProperty("slot").GetString()!;
    var output=Path.Combine(args[3],$"{slot}-{arm}.json");
    var variant=slot[0]=='B'?0:1;
    var input=row.GetProperty("current").EnumerateObject().ToDictionary(x=>x.Name,x=>x.Value);
    var instructions=baseline[variant];
    var schema=schemas[variant];
    if (audit)
    {
        // The blinded evidence reviewer receives shuffled drafts and current readings only.
        instructions=Prompt("evidence-review");
        // Use the actual field definitions given to the writer. Short column labels such as
        // 'mite' cannot be assessed in isolation. No past visit or target wording is included.
        if (variant==0)
        {
            const string start="rating = block rating";
            var index=baseline[0].IndexOf(start, StringComparison.Ordinal);
            if (index<0) throw new InvalidDataException("Missing banana field definitions.");
            instructions+="\nAuthoritative column definitions for checking banana claims. "+
                baseline[0][index..baseline[0].IndexOf("Counts are of surveyed blocks", StringComparison.Ordinal)]+
                " B = boron in a nutrient note, Ca = calcium, Mn = manganese. Do not flag the supplied terminology as unsupported. Always check the actual values and locations.";
        }
        schema=Prompt("review-schema");
        input.Add("Drafts",row.GetProperty("drafts"));
    }
    else if (next)
    {
        instructions+="\n"+revised[variant];
        if (arm>=1)
        {
            instructions+="\n"+Prompt("patterns");
            input.Add("History",row.GetProperty("history"));
        }
        if (arm==2)
        {
            instructions+="\n"+Prompt("field-writing");
            input.Add("Style",row.GetProperty("writing"));
        }
    }
    else if (arm>=1) instructions+="\n"+revised[variant];
    if (!next && arm>=2)
    {
        instructions+="\n"+graph;
        input.Add("Reference",row.GetProperty("links"));
    }
    if (!next && arm>=3)
    {
        instructions+="\n"+style;
        input.Add("WritingExamples",row.GetProperty("quotes"));
    }
    var evidence=JsonSerializer.Serialize(input);
    var fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        instructions+"\n"+schema+"\n"+evidence+"\n"+client.Model)));
    if (File.Exists(output))
    {
        using var old=JsonDocument.Parse(File.ReadAllBytes(output));
        if (old.RootElement.GetProperty("fingerprint").GetString()!=fingerprint)
            throw new InvalidOperationException("Refusing to mix different runs.");
        return;
    }
    if (Volatile.Read(ref errors)>=5) return;
    using (File.Open(output+".claim",FileMode.CreateNew,FileAccess.Write,FileShare.None)) {}
    string status="ok", model=client.Model;
    int promptTokens=0, completionTokens=0;
    object? text=null;
    try
    {
        var result=await client.GenerateAsync(instructions,evidence,schema,audit?9000:variant==0?4200:8000,cancel,
            audit?"evidence_review":variant==0?"banana_survey_comparison":"multi_crop_survey");
        model=result.Model;
        promptTokens=result.InputTokens;
        completionTokens=result.OutputTokens;
        if (variant==0 || audit)
        {
            using var json=JsonDocument.Parse(result.Text);
            text=json.RootElement.Clone();
        }
        else
        {
            // Parse exclusively against current facts. Historical examples cannot be used as citations.
            var proposals=(List<MultiCropAiProposal>)parse.Invoke(null,[result.Text, Context(input["Facts"])])!;
            text=proposals.ToDictionary(p=>p.Section.ToString(),p=>p.Text);
        }
    }
    catch (TargetInvocationException) {status="validation";}
    catch (JsonException) {status="validation";}
    // The SDK can wrap exhausted network retries in an aggregate. Record that single failure
    // and continue reviewing other cases without disclosing payloads or resending completed jobs.
    catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or OperationCanceledException ||
        ex is AggregateException aggregate && aggregate.Flatten().InnerExceptions.All(e =>
            e is OperationCanceledException or HttpRequestException or IOException))
    {
        status="provider";
        Interlocked.Increment(ref errors);
    }
    File.WriteAllText(output, JsonSerializer.Serialize(new {slot,arm,status,fingerprint,model,promptTokens,completionTokens,text}));
    var count=Interlocked.Increment(ref completed);
    if (count%8==0 || status!="ok") Console.WriteLine($"{count} finished, last {slot}/{arm} {status}");
});
Console.WriteLine($"New responses recorded: {completed}. Provider failures: {errors}.");
