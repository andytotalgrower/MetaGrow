using System.Globalization;
using ApiModels;

namespace MetaGrow.Web.Models;

// One draft owns the survey version and reason for every edit to this plant.
internal sealed class MultiCropPlantDraft
{
    public MultiCropFieldBlock Block { get; }
    public int PlantNo { get; }
    public DateTime Version { get; }
    public List<Reading> Rows { get; } = [];
    public string Reason { get; set; } = "";
    // A reason accompanies a reading correction and cannot be saved on its own.
    public bool Dirty => Rows.Any(r => r.Changed);
    public bool CanSave => !string.IsNullOrWhiteSpace(Reason) && Dirty
        && Rows.All(r => !r.Changed || r.Remove || !string.IsNullOrWhiteSpace(r.Value));

    public MultiCropPlantDraft(MultiCropFieldSheet sheet, MultiCropFieldBlock block, int plantNo)
    {
        Block = block;
        PlantNo = plantNo;
        Version = sheet.Version;
        var readings = sheet.Readings.Where(r => r.BlockId == block.Id).ToLookup(r => r.FieldId);
        foreach (var field in sheet.Fields)
        {
            var saved = readings[field.Id];
            // Growth is shared. The effective record can still sit at a former last plant number.
            int position = field.BlockWide ? saved.Select(r => (int?)r.PlantNo).Max() ?? block.PlantCount : plantNo;
            var observations = saved.Where(r => r.PlantNo == position).OrderBy(r => r.Id).ToList();
            foreach (var observation in observations) Rows.Add(new(field, position, observation));
            // Earlier values belong only to the plant where they were recorded. They never stand in for current growth.
            if (field.BlockWide && plantNo < position)
                foreach (var earlier in saved.Where(r => r.PlantNo == plantNo).OrderBy(r => r.Id))
                    Rows.Add(new(field, plantNo, earlier, earlierGrowth: true));
            if (observations.Count == 0 && field.Available && block.Included && position >= 1 && position <= block.PlantCount)
                Rows.Add(new(field, position, null));
        }
    }

    public MultiCropPlantChange ToChange() => new(Block.Id, PlantNo, Version, Reason.Trim(),
        Rows.Where(r => r.Changed).Select(r => new MultiCropPlantReadingChange(r.StoragePlantNo, r.Field.Id,
            r.Saved?.Id ?? 0, r.Saved?.Version ?? "", r.Remove ? null : r.Value.Trim(), r.Remove, r.EarlierGrowth)).ToList());

    internal sealed class Reading
    {
        public MultiCropFieldDefinition Field { get; }
        public int StoragePlantNo { get; }
        public MultiCropFieldReading? Saved { get; }
        public string Original { get; }
        public string Value { get; set; }
        public bool EarlierGrowth { get; }
        public bool Remove { get; set; }
        public bool Visible { get; set; }
        public bool Changed => Remove || !SameReading(Value.Trim(), Original.Trim());

        // Compare the typed values returned by the editors with the values loaded from the API.
        // Keep missing readings distinct from zero and preserve text and dropdown codes verbatim.
        private bool SameReading(string edited, string original)
        {
            if (edited == original) return true;
            if (Field.Numeric && decimal.TryParse(edited, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                && decimal.TryParse(original, NumberStyles.Float, CultureInfo.InvariantCulture, out var saved))
                return number == saved;
            if (Field.Kind == "date")
            {
                var culture = CultureInfo.GetCultureInfo("en-AU");
                return DateTime.TryParse(edited, culture, DateTimeStyles.None, out var date)
                    && DateTime.TryParse(original, culture, DateTimeStyles.None, out var savedDate) && date.Date == savedDate.Date;
            }
            return false;
        }
        public string InputId => $"plant-reading-{Field.Id}-{Saved?.Id ?? 0}";

        public Reading(MultiCropFieldDefinition field, int storagePlantNo, MultiCropFieldReading? saved, bool earlierGrowth = false)
        {
            Field = field;
            StoragePlantNo = storagePlantNo;
            Saved = saved;
            EarlierGrowth = earlierGrowth;
            Visible = saved is not null || field.Standard;
            // Preserve legacy numeric yes/no values unless the agronomist changes the choice.
            Original = field.Kind is "yn" or "ynm" && saved?.Value is "1" or "0"
                ? (saved.Value == "1" ? "Y" : "N") : saved?.Value ?? "";
            Value = Original;
        }
    }
}
