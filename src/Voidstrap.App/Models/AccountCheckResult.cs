namespace Voidstrap.Models;

public readonly record struct AccountCheckResult(int Valid, int Checked, int Unreachable)
{
    public string Summary =>
        string.Format(Strings.Accounts_Status_Checked, Valid, Checked) + (Unreachable > 0 ? "\n" + Strings.Ui_Friends_Failed : "");
}
