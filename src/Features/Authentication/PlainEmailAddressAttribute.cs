using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;

namespace Aptabase.Features.Authentication;

/// <summary>
/// Accepts a bare address only. [EmailAddress] also lets "Any Name &lt;me@example.com&gt;"
/// through, which mail providers deliver to me@example.com while the account lookup and the
/// limits per address see a different string.
/// </summary>
public partial class PlainEmailAddressAttribute : ValidationAttribute
{
    public PlainEmailAddressAttribute() : base("The {0} field is not a valid e-mail address.") { }

    public override bool IsValid(object? value) => value is string email && Plain().IsMatch(email.Trim());

    [GeneratedRegex(@"\A[^\s\p{C}<>()\[\],;:""\\@]+@[^\s\p{C}<>()\[\],;:""\\@]*[^\s\p{C}<>()\[\],;:""\\@.]\z")]
    private static partial Regex Plain();
}
