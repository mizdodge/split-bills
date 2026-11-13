using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Splitbill.Models;

namespace Splitbill.ViewModels;

public sealed class FoodPickupSettingsViewModel
{
    public IReadOnlyList<Splitbill.Services.PickupPointHistory> PointHistory { get; set; } = [];
    public bool Enabled { get; set; }
    public FoodPickupSelectionStrategy Strategy { get; set; }
    public IReadOnlyList<FoodPickupUserRowViewModel> Users { get; set; } = [];
    public IReadOnlyList<FoodPickupUserRowViewModel> PointUsers { get; set; } = [];
    public IReadOnlyList<FoodPickupHistoryRowViewModel> History { get; set; } = [];
}

public sealed class FoodPickupPointCorrectionViewModel
{
    public string UserId { get; set; } = string.Empty;
    public int? ExpectedBalance { get; set; }
    public int? NewBalance { get; set; }
    public string? Reason { get; set; }
    [BindNever, ValidateNever] public string DisplayName { get; set; } = string.Empty;
    [BindNever, ValidateNever] public string Username { get; set; } = string.Empty;
    [BindNever, ValidateNever] public int CurrentBalance { get; set; }
}

public sealed class FoodPickupSettingsPostViewModel
{
    public bool Enabled { get; set; }
    public FoodPickupSelectionStrategy Strategy { get; set; }
    public List<string> EligibleUserIds { get; set; } = [];
}

public sealed record FoodPickupUserRowViewModel(
    string Id,
    string Username,
    string DisplayName,
    string Role,
    bool IsEligible,
    bool IsDisabled,
    int ParticipationCount,
    int PickupCount,
    decimal PickupRatio,
    DateTimeOffset? LastPickupAt,
    string? LastPickupMerchant,
    int PriorityPoints = 0);

public sealed record FoodPickupHistoryRowViewModel(
    long TransactionId,
    string TransactionNumber,
    string MerchantName,
    string? PreviousSelectedUserName,
    string SelectedUserName,
    FoodPickupSelectionStrategy Strategy,
    FoodPickupDrawKind DrawKind,
    string? Reason,
    DateTimeOffset CreatedAt);
