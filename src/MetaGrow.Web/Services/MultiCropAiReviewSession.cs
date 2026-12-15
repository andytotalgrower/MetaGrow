using ApiModels;
using MetaGrow.Shared.Models;
using MetaGrow.Shared.Services;

namespace MetaGrow.Web.Services;

/// <summary>Proposals stay detached. Both persisted and currently typed comments take precedence over AI.</summary>
public sealed class MultiCropAiReviewSession
{
    private readonly GenericSurvey _survey;
    private readonly DateTime _version, _date;
    private readonly int _id, _agronomist;
    private readonly bool _automatic;
    private readonly Func<IEnumerable<int>> _readBlocks;
    private readonly Func<IEnumerable<int>> _readExclusions;
    private readonly HashSet<int> _blocks, _excluded;
    private readonly MultiCropSection[] _originalBlanks;
    private readonly Dictionary<string, string?> _originalText;

    public MultiCropAiReviewSession(MultiCropSurveyEditorDto editor, bool automatic)
        : this(editor.Survey, automatic, () => editor.ActiveBlockIds, () => []) { }

    public MultiCropAiReviewSession(BananaSurveyEditorDto editor, bool automatic)
        : this(editor.Survey, automatic, () => editor.Blocks.Where(b => b.IsActive).Select(b => b.BlockId),
            () => editor.FingerCountExcludedBlockIds) { }

    // Capture persisted eligibility once. Re-read live inputs after every asynchronous operation.
    private MultiCropAiReviewSession(GenericSurvey survey, bool automatic, Func<IEnumerable<int>> blocks,
        Func<IEnumerable<int>> exclusions)
    {
        _survey = survey;
        _automatic = automatic;
        _version = MultiCropAiRules.Version(survey);
        _id = survey.SurveyId;
        _date = survey.SurveyDate;
        _agronomist = survey.AgronomistId;
        _readBlocks = blocks;
        _readExclusions = exclusions;
        _blocks = blocks().ToHashSet();
        _excluded = exclusions().ToHashSet();
        _originalBlanks = Blanks();
        _originalText = survey is MultiCropSurvey multi ? MultiCropAiRules.Fields(multi) : [];
    }

    private MultiCropSection[] Blanks() => _survey is BananaSurvey banana
        ? MultiCropAiRules.EmptySections(banana) : MultiCropAiRules.EmptySections((MultiCropSurvey)_survey);
    public bool IsBanana => _survey is BananaSurvey;
    private readonly Dictionary<MultiCropSection, string> _accepted = [];
    private readonly List<MultiCropAiProposal> _pending = [];
    private string _generatedGuidance = "";

    public int SurveyId => _id;
    public bool Automatic => _automatic && _blocks.Count > 0 && Available.Length > 0;
    public bool IsCurrent => _survey.SurveyId == _id && _survey.StatusId == MultiCropSurveyStatus.InProgress
        && MultiCropAiRules.Version(_survey) == _version && _survey.SurveyDate == _date
        && _survey.AgronomistId == _agronomist && _blocks.SetEquals(_readBlocks()) && _excluded.SetEquals(_readExclusions());
    public MultiCropSection[] Available => IsCurrent
        ? _originalBlanks.Intersect(Blanks()).ToArray() : [];
    public MultiCropAiBatch? Batch { get; private set; }
    public string Guidance { get; set; } = "";
    public bool GuidanceChanged => Batch is not null && Guidance != _generatedGuidance;
    public List<MultiCropAiProposal> Pending => _pending.Where(p => Available.Contains(p.Section)).ToList();
    public Dictionary<MultiCropSection, string> Edits { get; } = [];
    public MultiCropAiRequest Request() => new(_version, Available, Guidance.Trim());

    public void Show(MultiCropAiBatch batch, MultiCropAiRequest request)
    {
        if (!IsCurrent || request.Version != _version || request.Guidance != Guidance.Trim()) return;
        _pending.Clear();
        Edits.Clear();
        Batch = batch;
        _generatedGuidance = Guidance;
        foreach (var proposal in batch.Proposals.Where(p => request.Sections.Contains(p.Section) && Available.Contains(p.Section)))
        {
            _pending.Add(proposal);
            Edits[proposal.Section] = proposal.Text;
        }
    }

    public void Dismiss(MultiCropAiProposal proposal) => _pending.Remove(proposal);

    // A bulk operation never confirms a priority or an uncertain finding on the agronomist's behalf.
    public MultiCropAiSelection? Select(MultiCropAiProposal? single)
    {
        if (!IsCurrent || Batch is null || GuidanceChanged) return null;
        var sections = Pending.Where(p => (single is null ? !IsBanana && !p.Confirm && p.Section != MultiCropSection.KeyFindings : p == single)
            && !string.IsNullOrWhiteSpace(Edits[p.Section])).Select(p => p.Section).Distinct().ToArray();
        return sections.Length == 0 ? null : new(Batch.Receipt, sections);
    }

    public int Apply(MultiCropAiSelection selection)
    {
        if (Batch is null || selection.Receipt != Batch.Receipt || !IsCurrent || GuidanceChanged) return 0;
        var count = 0;
        // Check the live editors again after awaiting validation. Never append to or replace an occupied field.
        foreach (var proposal in Pending.Where(p => selection.Sections.Contains(p.Section)))
        {
            var text = Edits[proposal.Section].Trim();
            if (text.Length == 0 || !Available.Contains(proposal.Section)) continue;
            if (_survey is BananaSurvey banana)
            {
                if (proposal.Section != MultiCropSection.Observations) continue;
                banana.Comments1 = text;
            }
            else
            {
                var multi = (MultiCropSurvey)_survey;
                switch (proposal.Section)
                {
                    case MultiCropSection.KeyFindings: multi.KeyFindings1 = text; break;
                    case MultiCropSection.PlantHealth: multi.PlantHealthComments = text; break;
                    case MultiCropSection.Pests: multi.BeneficialPestComments = text; break;
                    case MultiCropSection.Disease: multi.DiseaseComments = text; break;
                    case MultiCropSection.SoilMoisture: multi.SoilMoistureComments = text; break;
                    default: continue;
                }
            }
            _accepted[proposal.Section] = selection.Receipt;
            _pending.Remove(proposal);
            count++;
        }
        return count;
    }

    // Clearing a staged suggestion is an ordinary manual edit. Regeneration cannot lose earlier acceptances.
    public MultiCropAiReview? ReviewForSave(IReadOnlyList<string?>? findings = null)
    {
        var groups = _accepted.Where(p => !string.IsNullOrWhiteSpace(_survey is BananaSurvey banana
                ? banana.Comments1 : MultiCropAiRules.Text((MultiCropSurvey)_survey, p.Key)))
            .GroupBy(p => p.Value).Select(g => new MultiCropAiSelection(g.Key, g.Select(p => p.Key).ToArray())).ToArray();
        if (groups.Length == 0) return null;
        // The banana editor holds the six manual findings separately from the source survey.
        if (_survey is BananaSurvey survey)
        {
            var changes = survey.KeyFindings.Where(f => findings is not null && f.SequenceNo > 0 &&
                f.SequenceNo <= findings.Count && findings[f.SequenceNo - 1] != f.KeyFinding)
                .Select(f => $"KeyFinding{f.SequenceNo}").ToArray();
            return new(groups, changes);
        }
        var manual = MultiCropAiRules.Fields((MultiCropSurvey)_survey)
            .Where(field => !string.IsNullOrWhiteSpace(_originalText[field.Key]) && _originalText[field.Key] != field.Value)
            .Select(field => field.Key).ToArray();
        return new(groups, manual);
    }
}
