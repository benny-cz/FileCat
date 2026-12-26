using FileCat.Localization.Tests.Support;

namespace FileCat.Localization.Tests;

/// <summary>
/// <c>rewrite</c> on one file for each rule of <c>CONVERSION_RULES.md</c> §3. A file of <c>Fixtures/rewrite</c> shows the code
/// before and after, with its catalog. The numbers are the statements that the rules convert by themselves, those that a
/// person accepted, and those that are left for a person to write.
/// </summary>
public sealed partial class RewriterTests(ConvertedRules rules) : IClassFixture<ConvertedRules>
{
    [Fact]
    public void C01_whole_sentence_or_label() => rules.Check("C01", converted: 4);

    [Fact]
    public void C01a_const_default_value_and_static_field() => rules.Check("C01a", converted: 3, proposals: 1, byHand: 1);

    [Fact]
    public void C02_values_become_placeholders() => rules.Check("C02", converted: 5);

    [Fact]
    public void C03_pieces_that_code_joins() => rules.Check("C03", converted: 1, proposals: 2, byHand: 1);

    [Fact]
    public void C04_words_chosen_in_a_sentence() => rules.Check("C04", converted: 1, proposals: 2);

    [Fact]
    public void C05_counted_nouns() => rules.Check("C05", converted: 3);

    [Fact]
    public void C06_two_numbers_and_a_number_that_is_not_shown() => rules.Check("C06", converted: 1, proposals: 1, byHand: 1);

    [Fact]
    public void C07_lists_and_lines() => rules.Check("C07", converted: 0, proposals: 2);

    [Fact]
    public void C08_keys_in_a_sentence() => rules.Check("C08", converted: 4);

    [Fact]
    public void C09_names_from_outside_stay() => rules.Check("C09", converted: 2, proposals: 2);

    [Fact]
    public void C10_exceptions() => rules.Check("C10", converted: 5, proposals: 4);

    [Fact]
    public void C10_rewrapped_message_uses_ForPeople()
    {
        Assert.Contains("throw Fault.New<IOException>(ErrorText.ForPeople(inner), inner);", rules.Report);
        Assert.Contains("C-10: another exception's message, framed when it is not FileCat's own", rules.Report);
    }

    [Fact]
    public void C11_quotation_marks() => rules.Check("C11", converted: 3);

    [Fact]
    public void C12_sizes_dates_and_other_typed_values() => rules.Check("C12", converted: 5, proposals: 1);

    [Fact]
    public void C13_attributes_of_an_AXAML_file() => rules.Check("C13", converted: 4, byHand: 1);

    [Fact]
    public void C14_a_changed_text_is_left_to_a_person() => rules.Check("C14", converted: 1, proposals: 1, byHand: 1);

    [Fact]
    public void C15_rows_of_keys() => rules.Check("C15", converted: 2, proposals: 2);

    [Fact]
    public void C16_a_name_of_an_enum_in_a_sentence() => rules.Check("C16", converted: 0, proposals: 1, byHand: 1);

    [Fact]
    public void C17_tables_of_words() => rules.Check("C17", converted: 1, proposals: 2);

    [Fact]
    public void Second_run_changes_nothing()
    {
        var before = rules.State();
        string report = rules.Rewrite();
        Assert.Contains("Converted: 0 statements with 0 texts.", report);
        Assert.Equal(before, rules.State());
    }
}
