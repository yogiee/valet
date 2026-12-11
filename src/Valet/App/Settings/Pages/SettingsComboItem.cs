namespace Valet.App.Settings.Pages;

/// <summary>
/// ComboBox row that shows human prose (<see cref="Display"/>) but round-trips the stored config
/// value (<see cref="Value"/>). Used with <c>DisplayMemberPath="Display"</c> and
/// <c>SelectedValuePath="Value"</c>.
/// </summary>
internal sealed record SettingsComboItem(object Value, string Display)
{
    public override string ToString() => Display;
}
