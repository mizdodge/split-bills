using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Splitbill.Models;

namespace Splitbill.Services;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AutoAssignmentExceptionKind
{
    UnmatchedOrder = 0,
    UnassignedReceiptItem = 1,
    UnassignedReceiptQuantity = 2,
    OverAllocatedReceiptQuantity = 3,
    AmbiguousItem = 4,
    AmbiguousParticipantIdentity = 5
}

public sealed class AutoAssignmentMemberOption
{
    public string MemberId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
}

public sealed class AutoAssignedParticipant
{
    public string ParticipantRef { get; set; } = string.Empty;
    public string ClientKey { get; set; } = string.Empty;
    public string? UserId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string RawName { get; set; } = string.Empty;
    public bool IsMatchedMember { get; set; }
    public bool IsAmbiguousIdentity { get; set; }
    public string? IdentityNote { get; set; }
    public List<AutoAssignmentMemberOption> CandidateMembers { get; set; } = [];
}

public sealed class AutoAssignedItemGroup
{
    public int Quantity { get; set; }
    public List<string> ParticipantKeys { get; set; } = [];
    public bool IsShared { get; set; }
    public decimal Confidence { get; set; } = 1m;
    public bool NeedsReview { get; set; }
    public string? MatchedOrderText { get; set; }
    public string? ReviewNote { get; set; }
}

public sealed class AutoAssignmentException
{
    public AutoAssignmentExceptionKind Kind { get; set; }
    public long? ReceiptItemId { get; set; }
    public int? ReceiptLineNumber { get; set; }
    public string? ReceiptItemName { get; set; }
    public string? ParticipantKey { get; set; }
    public string? ParticipantName { get; set; }
    public string? OrderedItemName { get; set; }
    public int? RequestedQuantity { get; set; }
    public int? ReceiptQuantity { get; set; }
    public int? AssignedQuantity { get; set; }
    public string Message { get; set; } = string.Empty;
    public List<AutoAssignmentMemberOption> CandidateMembers { get; set; } = [];
    public List<int> CandidateLineNumbers { get; set; } = [];
}

public sealed class AutoAssignmentPlan
{
    public string SchemaVersion { get; set; } = "1.0";
    public bool IsNamesOnly { get; set; }
    public bool HasItemAssignments { get; set; }
    public List<AutoAssignedParticipant> Participants { get; set; } = [];
    public Dictionary<long, List<AutoAssignedItemGroup>> ItemGroups { get; set; } = [];
    public Dictionary<long, List<AutoAssignedItemGroup>> RawAssignmentsByItemId { get; set; } = [];
    public List<AutoAssignmentException> StaticExceptions { get; set; } = [];
    public List<AutoAssignmentException> Exceptions { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
    public List<long> UnresolvedItemIds { get; set; } = [];
    public int MatchedMemberCount { get; set; }
    public int GuestCount { get; set; }
    public int TotalReceiptItems { get; set; }
    public int FullyAssignedItemCount { get; set; }
    public int UnresolvedItemCount { get; set; }
}

public interface IOrderListReconciliationService
{
    AutoAssignmentPlan Reconcile(
        IReadOnlyList<TransactionItem> receiptItems,
        OrderListAssignmentAiResult? aiResult,
        IReadOnlyList<WorkspaceMemberCandidate> activeMembers);

    AutoAssignmentPlan ReconcileAfterReceiptEdit(
        AutoAssignmentPlan existingPlan,
        IReadOnlyList<TransactionItem> updatedItems,
        IReadOnlyList<WorkspaceMemberCandidate> activeMembers);

    string Serialize(AutoAssignmentPlan plan);
    AutoAssignmentPlan? Deserialize(string? json);
}

public sealed partial class OrderListReconciliationService : IOrderListReconciliationService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private const decimal MemberMatchMinConfidence = 0.85m;
    private const decimal ItemMatchReviewThreshold = 0.80m;

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex MultiWhitespaceRegex();

    [GeneratedRegex(@"^[\d]+[\.\)\-\s]+|^[\-\*\•]\s+", RegexOptions.Compiled)]
    private static partial Regex LeadingListMarkerRegex();

    public AutoAssignmentPlan Reconcile(
        IReadOnlyList<TransactionItem> receiptItems,
        OrderListAssignmentAiResult? aiResult,
        IReadOnlyList<WorkspaceMemberCandidate> activeMembers)
    {
        var orderedItems = receiptItems.OrderBy(x => x.LineNumber).ThenBy(x => x.Id).ToList();
        var plan = new AutoAssignmentPlan
        {
            TotalReceiptItems = orderedItems.Count
        };

        if (aiResult is null)
        {
            plan.Warnings.Add("AI order list output was empty; assign participants manually.");
            FinalizeMetrics(plan, orderedItems);
            return plan;
        }

        plan.Warnings.AddRange(aiResult.Warnings.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.Ordinal));

        var (participants, refToParticipant, identityExceptions) = ResolveParticipants(aiResult.Participants ?? [], activeMembers);
        plan.Participants = participants;
        plan.StaticExceptions.AddRange(identityExceptions);

        var isNamesOnly = aiResult.IsNamesOnly ||
                          ((aiResult.Assignments?.Count ?? 0) == 0 &&
                           (aiResult.UnmatchedOrders?.Count ?? 0) == 0 &&
                           (aiResult.AmbiguousItems?.Count ?? 0) == 0);
        plan.IsNamesOnly = isNamesOnly;

        if (!isNamesOnly)
        {
            var itemsByLineNumber = orderedItems
                .GroupBy(x => x.LineNumber)
                .ToDictionary(x => x.Key, x => x.First());

            // 1. Convert unmatched orders from AI
            foreach (var unmatched in aiResult.UnmatchedOrders ?? [])
            {
                if (string.IsNullOrWhiteSpace(unmatched.OrderedItemName)) continue;
                refToParticipant.TryGetValue(unmatched.ParticipantRef ?? string.Empty, out var owner);
                plan.StaticExceptions.Add(new AutoAssignmentException
                {
                    Kind = AutoAssignmentExceptionKind.UnmatchedOrder,
                    ParticipantKey = owner?.ClientKey,
                    ParticipantName = owner?.DisplayName ?? unmatched.ParticipantRef,
                    OrderedItemName = unmatched.OrderedItemName.Trim(),
                    RequestedQuantity = Math.Max(1, unmatched.OrderedQuantity),
                    Message = string.IsNullOrWhiteSpace(unmatched.Reason)
                        ? $"{owner?.DisplayName ?? "Participant"} ordered \"{unmatched.OrderedItemName.Trim()}\" (×{Math.Max(1, unmatched.OrderedQuantity)}), which does not appear on the receipt."
                        : $"{owner?.DisplayName ?? "Participant"}: {unmatched.OrderedItemName.Trim()} (×{Math.Max(1, unmatched.OrderedQuantity)}) — {unmatched.Reason.Trim()}"
                });
            }

            // 2. Convert ambiguous items from AI
            foreach (var ambiguous in aiResult.AmbiguousItems ?? [])
            {
                if (string.IsNullOrWhiteSpace(ambiguous.OrderedItemName)) continue;
                AutoAssignedParticipant? owner = null;
                if (!string.IsNullOrWhiteSpace(ambiguous.ParticipantRef))
                    refToParticipant.TryGetValue(ambiguous.ParticipantRef, out owner);

                var validCandidates = (ambiguous.CandidateReceiptLineNumbers ?? [])
                    .Where(itemsByLineNumber.ContainsKey)
                    .Distinct()
                    .OrderBy(x => x)
                    .ToList();

                var candidateSummary = validCandidates.Count > 0
                    ? string.Join(", ", validCandidates.Select(line => $"#{line} {itemsByLineNumber[line].Name}"))
                    : null;

                plan.StaticExceptions.Add(new AutoAssignmentException
                {
                    Kind = AutoAssignmentExceptionKind.AmbiguousItem,
                    ParticipantKey = owner?.ClientKey,
                    ParticipantName = owner?.DisplayName,
                    OrderedItemName = ambiguous.OrderedItemName.Trim(),
                    RequestedQuantity = Math.Max(1, ambiguous.OrderedQuantity),
                    CandidateLineNumbers = validCandidates,
                    Message = candidateSummary is not null
                        ? $"{(owner is not null ? owner.DisplayName + ": " : string.Empty)}\"{ambiguous.OrderedItemName.Trim()}\" (×{Math.Max(1, ambiguous.OrderedQuantity)}) is ambiguous between {candidateSummary}. {ambiguous.Reason}".Trim()
                        : $"{(owner is not null ? owner.DisplayName + ": " : string.Empty)}\"{ambiguous.OrderedItemName.Trim()}\" (×{Math.Max(1, ambiguous.OrderedQuantity)}) needs review. {ambiguous.Reason}".Trim()
                });
            }

            // 3. Map AI line assignments to real TransactionItem IDs and validate participant references
            var rawByItem = new Dictionary<long, List<AutoAssignedItemGroup>>();
            foreach (var assignment in aiResult.Assignments ?? [])
            {
                if (assignment.Quantity <= 0) continue;
                var resolvedKeys = (assignment.ParticipantRefs ?? [])
                    .Where(r => !string.IsNullOrWhiteSpace(r))
                    .Select(r => refToParticipant.TryGetValue(r.Trim(), out var p) ? p.ClientKey : null)
                    .Where(k => k is not null)
                    .Select(k => k!)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                if (resolvedKeys.Count == 0)
                {
                    plan.Warnings.Add($"Skipped assignment for receipt row #{assignment.ReceiptLineNumber} because no valid participant reference was found.");
                    continue;
                }

                if (!itemsByLineNumber.TryGetValue(assignment.ReceiptLineNumber, out var receiptItem))
                {
                    var ownerNames = string.Join(", ", resolvedKeys.Select(key => participants.FirstOrDefault(p => p.ClientKey == key)?.DisplayName ?? key));
                    plan.StaticExceptions.Add(new AutoAssignmentException
                    {
                        Kind = AutoAssignmentExceptionKind.UnmatchedOrder,
                        ParticipantKey = resolvedKeys.Count == 1 ? resolvedKeys[0] : null,
                        ParticipantName = ownerNames,
                        OrderedItemName = assignment.MatchedOrderText ?? $"Row #{assignment.ReceiptLineNumber}",
                        RequestedQuantity = assignment.Quantity,
                        Message = $"{ownerNames}: \"{assignment.MatchedOrderText ?? $"Row #{assignment.ReceiptLineNumber}"}\" (×{assignment.Quantity}) referenced receipt row #{assignment.ReceiptLineNumber}, which does not exist on the receipt."
                    });
                    continue;
                }

                if (!rawByItem.TryGetValue(receiptItem.Id, out var groups))
                {
                    groups = [];
                    rawByItem[receiptItem.Id] = groups;
                }

                groups.Add(new AutoAssignedItemGroup
                {
                    Quantity = assignment.Quantity,
                    ParticipantKeys = resolvedKeys,
                    IsShared = assignment.IsShared || resolvedKeys.Count > 1,
                    Confidence = Math.Round(Math.Clamp(assignment.Confidence, 0m, 1m), 2, MidpointRounding.AwayFromZero),
                    NeedsReview = assignment.NeedsReview || assignment.Confidence < ItemMatchReviewThreshold,
                    MatchedOrderText = assignment.MatchedOrderText,
                    ReviewNote = assignment.ReviewNote
                });
            }

            plan.RawAssignmentsByItemId = rawByItem;
            ReconcileItemQuantities(plan, orderedItems);
        }

        FinalizeMetrics(plan, orderedItems);
        return plan;
    }

    public AutoAssignmentPlan ReconcileAfterReceiptEdit(
        AutoAssignmentPlan existingPlan,
        IReadOnlyList<TransactionItem> updatedItems,
        IReadOnlyList<WorkspaceMemberCandidate> activeMembers)
    {
        ArgumentNullException.ThrowIfNull(existingPlan);
        var orderedItems = updatedItems.OrderBy(x => x.LineNumber).ThenBy(x => x.Id).ToList();
        var itemIdSet = orderedItems.Select(x => x.Id).ToHashSet();
        var activeMemberById = activeMembers.ToDictionary(x => x.MemberId, StringComparer.Ordinal);

        // Preserve resolved participants, falling back to guest if a previously matched member was disabled.
        var participants = existingPlan.Participants.Select(p =>
        {
            var stillActive = !string.IsNullOrWhiteSpace(p.UserId) && activeMemberById.ContainsKey(p.UserId);
            return new AutoAssignedParticipant
            {
                ParticipantRef = p.ParticipantRef,
                ClientKey = stillActive ? $"user:{p.UserId}" : (p.ClientKey.StartsWith("guest:", StringComparison.Ordinal) ? p.ClientKey : $"guest:auto-{SanitizeRef(p.ParticipantRef)}"),
                UserId = stillActive ? p.UserId : null,
                DisplayName = stillActive ? activeMemberById[p.UserId!].DisplayName : p.DisplayName,
                RawName = p.RawName,
                IsMatchedMember = stillActive,
                IsAmbiguousIdentity = p.IsAmbiguousIdentity,
                IdentityNote = p.IdentityNote,
                CandidateMembers = p.CandidateMembers
                    .Where(c => activeMemberById.ContainsKey(c.MemberId))
                    .ToList()
            };
        }).ToList();

        var keyRemap = existingPlan.Participants
            .Select((oldP, index) => (OldKey: oldP.ClientKey, NewKey: participants[index].ClientKey))
            .ToDictionary(x => x.OldKey, x => x.NewKey, StringComparer.Ordinal);

        var updatedPlan = new AutoAssignmentPlan
        {
            SchemaVersion = existingPlan.SchemaVersion,
            IsNamesOnly = existingPlan.IsNamesOnly,
            Participants = participants,
            StaticExceptions = existingPlan.StaticExceptions
                .Where(e => e.ReceiptItemId is null || itemIdSet.Contains(e.ReceiptItemId.Value))
                .ToList(),
            Warnings = [.. existingPlan.Warnings],
            TotalReceiptItems = orderedItems.Count
        };

        if (!updatedPlan.IsNamesOnly)
        {
            var participantNames = participants.ToDictionary(x => x.ClientKey, x => x.DisplayName, StringComparer.Ordinal);
            foreach (var (itemId, groups) in existingPlan.RawAssignmentsByItemId)
            {
                var remappedGroups = groups.Select(g => new AutoAssignedItemGroup
                {
                    Quantity = g.Quantity,
                    ParticipantKeys = g.ParticipantKeys
                        .Select(k => keyRemap.TryGetValue(k, out var mapped) ? mapped : k)
                        .Where(participantNames.ContainsKey)
                        .Distinct(StringComparer.Ordinal)
                        .ToList(),
                    IsShared = g.IsShared,
                    Confidence = g.Confidence,
                    NeedsReview = g.NeedsReview,
                    MatchedOrderText = g.MatchedOrderText,
                    ReviewNote = g.ReviewNote
                }).Where(g => g.Quantity > 0 && g.ParticipantKeys.Count > 0).ToList();

                if (remappedGroups.Count == 0) continue;

                if (!itemIdSet.Contains(itemId))
                {
                    foreach (var group in remappedGroups)
                    {
                        var names = string.Join(", ", group.ParticipantKeys.Select(k => participantNames[k]));
                        updatedPlan.StaticExceptions.Add(new AutoAssignmentException
                        {
                            Kind = AutoAssignmentExceptionKind.UnmatchedOrder,
                            ParticipantKey = group.ParticipantKeys.Count == 1 ? group.ParticipantKeys[0] : null,
                            ParticipantName = names,
                            OrderedItemName = group.MatchedOrderText ?? $"Removed item #{itemId}",
                            RequestedQuantity = group.Quantity,
                            Message = $"{names}: \"{group.MatchedOrderText ?? "Removed item"}\" (×{group.Quantity}) was assigned to a receipt line that was removed during review."
                        });
                    }
                    continue;
                }

                updatedPlan.RawAssignmentsByItemId[itemId] = remappedGroups;
            }

            ReconcileItemQuantities(updatedPlan, orderedItems);
        }

        FinalizeMetrics(updatedPlan, orderedItems);
        return updatedPlan;
    }

    public string Serialize(AutoAssignmentPlan plan) => JsonSerializer.Serialize(plan, JsonOptions);

    public AutoAssignmentPlan? Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<AutoAssignmentPlan>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static (List<AutoAssignedParticipant> Participants, Dictionary<string, AutoAssignedParticipant> ByRef, List<AutoAssignmentException> Exceptions) ResolveParticipants(
        IReadOnlyList<OrderListParticipantAiResult> rawParticipants,
        IReadOnlyList<WorkspaceMemberCandidate> activeMembers)
    {
        var memberById = activeMembers.ToDictionary(x => x.MemberId, StringComparer.Ordinal);
        var normalizedEntries = new List<(OrderListParticipantAiResult Source, string Ref, string CleanName, string NormalizedKey)>();
        var usedRefs = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < rawParticipants.Count; i++)
        {
            var entry = rawParticipants[i];
            var cleanName = CleanName(entry.RawName);
            if (string.IsNullOrWhiteSpace(cleanName)) continue;

            var rawRef = string.IsNullOrWhiteSpace(entry.ParticipantRef) ? $"p{i + 1}" : entry.ParticipantRef.Trim();
            var uniqueRef = rawRef;
            var suffix = 2;
            while (!usedRefs.Add(uniqueRef))
                uniqueRef = $"{rawRef}_{suffix++}";

            normalizedEntries.Add((entry, uniqueRef, cleanName, NormalizeForCompare(cleanName)));
        }

        var nameCounts = normalizedEntries
            .GroupBy(x => x.NormalizedKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.Count(), StringComparer.OrdinalIgnoreCase);

        var claimedMemberIds = new HashSet<string>(StringComparer.Ordinal);
        var resolved = new List<AutoAssignedParticipant>(normalizedEntries.Count);
        var byRef = new Dictionary<string, AutoAssignedParticipant>(StringComparer.Ordinal);
        var exceptions = new List<AutoAssignmentException>();
        var duplicateCounters = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        // First pass: check if multiple distinct order-list entries claim the same AI matchedMemberId
        var aiMemberClaimCounts = normalizedEntries
            .Where(x => !string.IsNullOrWhiteSpace(x.Source.MatchedMemberId))
            .GroupBy(x => x.Source.MatchedMemberId!, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.Count(), StringComparer.Ordinal);

        foreach (var (source, participantRef, cleanName, normalizedKey) in normalizedEntries)
        {
            var isDuplicateInList = nameCounts[normalizedKey] > 1;
            var deterministicCandidates = FindMatchingMembers(cleanName, activeMembers);
            var aiCandidates = (source.CandidateMemberIds ?? [])
                .Where(memberById.ContainsKey)
                .Select(id => memberById[id])
                .ToList();
            var allCandidates = deterministicCandidates
                .Concat(aiCandidates)
                .Concat(!string.IsNullOrWhiteSpace(source.MatchedMemberId) && memberById.TryGetValue(source.MatchedMemberId, out var aiMatched) ? [aiMatched] : [])
                .GroupBy(x => x.MemberId, StringComparer.Ordinal)
                .Select(x => x.First())
                .ToList();

            WorkspaceMemberCandidate? unambiguousMember = null;
            var isAmbiguous = source.IsAmbiguousIdentity || isDuplicateInList;
            string? identityNote = source.IdentityNote;

            if (isDuplicateInList)
            {
                identityNote = string.IsNullOrWhiteSpace(identityNote)
                    ? $"Multiple people named \"{cleanName}\" appeared in the list. Kept separate so identities are not merged."
                    : identityNote;
            }
            else
            {
                // Exact username / email / unique full display name match
                var exactMatch = FindExactUniqueMember(cleanName, activeMembers);
                if (exactMatch is not null && !claimedMemberIds.Contains(exactMatch.MemberId))
                {
                    unambiguousMember = exactMatch;
                    isAmbiguous = false;
                }
                else if (!source.IsAmbiguousIdentity &&
                         !string.IsNullOrWhiteSpace(source.MatchedMemberId) &&
                         memberById.TryGetValue(source.MatchedMemberId, out var suggested) &&
                         source.MatchConfidence >= MemberMatchMinConfidence &&
                         aiMemberClaimCounts.GetValueOrDefault(suggested.MemberId) == 1 &&
                         !claimedMemberIds.Contains(suggested.MemberId) &&
                         deterministicCandidates.Count <= 1)
                {
                    unambiguousMember = suggested;
                }
                else if (!source.IsAmbiguousIdentity &&
                         deterministicCandidates.Count == 1 &&
                         !claimedMemberIds.Contains(deterministicCandidates[0].MemberId) &&
                         aiCandidates.Count <= 1)
                {
                    unambiguousMember = deterministicCandidates[0];
                }
                else if (allCandidates.Count > 1 ||
                         (allCandidates.Count == 1 && (source.IsAmbiguousIdentity ||
                                                       (!string.IsNullOrWhiteSpace(source.MatchedMemberId) &&
                                                        (source.MatchConfidence < MemberMatchMinConfidence ||
                                                         aiMemberClaimCounts.GetValueOrDefault(source.MatchedMemberId) > 1 ||
                                                         claimedMemberIds.Contains(source.MatchedMemberId))))))
                {
                    isAmbiguous = true;
                    if (string.IsNullOrWhiteSpace(identityNote))
                    {
                        identityNote = allCandidates.Count > 1
                            ? $"\"{cleanName}\" matches multiple workspace members ({string.Join(", ", allCandidates.Select(c => $"{c.DisplayName} (@{c.UserName})"))}). Kept as guest for review."
                            : $"Uncertain member match for \"{cleanName}\". Kept as guest for review.";
                    }
                }
            }

            if (unambiguousMember is not null)
            {
                claimedMemberIds.Add(unambiguousMember.MemberId);
                var participant = new AutoAssignedParticipant
                {
                    ParticipantRef = participantRef,
                    ClientKey = $"user:{unambiguousMember.MemberId}",
                    UserId = unambiguousMember.MemberId,
                    DisplayName = unambiguousMember.DisplayName,
                    RawName = cleanName,
                    IsMatchedMember = true,
                    IsAmbiguousIdentity = false
                };
                resolved.Add(participant);
                byRef[participantRef] = participant;
                continue;
            }

            var displayName = cleanName;
            if (isDuplicateInList)
            {
                var nextNumber = duplicateCounters.GetValueOrDefault(normalizedKey) + 1;
                duplicateCounters[normalizedKey] = nextNumber;
                displayName = $"{cleanName} (#{nextNumber})";
            }

            var guestParticipant = new AutoAssignedParticipant
            {
                ParticipantRef = participantRef,
                ClientKey = $"guest:auto-{SanitizeRef(participantRef)}",
                UserId = null,
                DisplayName = displayName,
                RawName = cleanName,
                IsMatchedMember = false,
                IsAmbiguousIdentity = isAmbiguous,
                IdentityNote = identityNote,
                CandidateMembers = allCandidates.Select(c => new AutoAssignmentMemberOption
                {
                    MemberId = c.MemberId,
                    DisplayName = c.DisplayName,
                    UserName = c.UserName
                }).ToList()
            };
            resolved.Add(guestParticipant);
            byRef[participantRef] = guestParticipant;
        }

        // Guarantee strictly unique display names across all resolved participants (e.g. if a guest name collides with a member's DisplayName).
        var usedDisplayNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var participant in resolved)
        {
            if (usedDisplayNames.Add(participant.DisplayName)) continue;

            var baseName = participant.DisplayName;
            var counter = 2;
            while (!usedDisplayNames.Add($"{baseName} (#{counter})"))
                counter++;
            participant.DisplayName = $"{baseName} (#{counter})";
            participant.IsAmbiguousIdentity = true;
            participant.IdentityNote ??= $"Disambiguated duplicate display name \"{baseName}\". Verify identity before saving.";
        }

        foreach (var participant in resolved.Where(x => x.IsAmbiguousIdentity))
        {
            exceptions.Add(new AutoAssignmentException
            {
                Kind = AutoAssignmentExceptionKind.AmbiguousParticipantIdentity,
                ParticipantKey = participant.ClientKey,
                ParticipantName = participant.DisplayName,
                Message = participant.IdentityNote ?? $"Verify identity for \"{participant.DisplayName}\".",
                CandidateMembers = participant.CandidateMembers
            });
        }

        return (resolved, byRef, exceptions);
    }

    private static void ReconcileItemQuantities(AutoAssignmentPlan plan, IReadOnlyList<TransactionItem> orderedItems)
    {
        plan.ItemGroups.Clear();
        plan.Exceptions = [.. plan.StaticExceptions];
        var participantNames = plan.Participants.ToDictionary(x => x.ClientKey, x => x.DisplayName, StringComparer.Ordinal);
        var unresolvedIds = new HashSet<long>();

        // Any item referenced by static AmbiguousItem candidate line numbers is also flagged for review.
        var lineToItemId = orderedItems.GroupBy(x => x.LineNumber).ToDictionary(x => x.Key, x => x.First().Id);
        foreach (var ex in plan.StaticExceptions.Where(x => x.Kind == AutoAssignmentExceptionKind.AmbiguousItem))
        {
            foreach (var lineNumber in ex.CandidateLineNumbers)
            {
                if (lineToItemId.TryGetValue(lineNumber, out var candidateItemId))
                    unresolvedIds.Add(candidateItemId);
            }
        }

        foreach (var item in orderedItems)
        {
            var receiptQty = (int)Math.Max(1, decimal.Truncate(item.Quantity));
            plan.RawAssignmentsByItemId.TryGetValue(item.Id, out var rawGroups);
            rawGroups ??= [];

            var normalizedGroups = MergeIdenticalGroups(rawGroups);
            var totalRequested = normalizedGroups.Sum(x => x.Quantity);

            if (totalRequested == 0)
            {
                plan.ItemGroups[item.Id] = [new AutoAssignedItemGroup { Quantity = receiptQty, ParticipantKeys = [] }];
                unresolvedIds.Add(item.Id);
                plan.Exceptions.Add(new AutoAssignmentException
                {
                    Kind = AutoAssignmentExceptionKind.UnassignedReceiptItem,
                    ReceiptItemId = item.Id,
                    ReceiptLineNumber = item.LineNumber,
                    ReceiptItemName = item.Name,
                    ReceiptQuantity = receiptQty,
                    AssignedQuantity = 0,
                    Message = $"Row #{item.LineNumber} · {item.Name} (qty {receiptQty}) has no assigned participants."
                });
                continue;
            }

            if (totalRequested > receiptQty)
            {
                // Receipt is the source of truth: never fabricate extra receipt quantity and never silently drop a person's order.
                plan.ItemGroups[item.Id] = [new AutoAssignedItemGroup { Quantity = receiptQty, ParticipantKeys = [] }];
                unresolvedIds.Add(item.Id);
                var requestedSummary = string.Join(", ", normalizedGroups.Select(g =>
                {
                    var who = string.Join(" + ", g.ParticipantKeys.Select(k => participantNames.GetValueOrDefault(k, k)));
                    return $"{who} ×{g.Quantity}";
                }));
                plan.Exceptions.Add(new AutoAssignmentException
                {
                    Kind = AutoAssignmentExceptionKind.OverAllocatedReceiptQuantity,
                    ReceiptItemId = item.Id,
                    ReceiptLineNumber = item.LineNumber,
                    ReceiptItemName = item.Name,
                    ReceiptQuantity = receiptQty,
                    RequestedQuantity = totalRequested,
                    AssignedQuantity = 0,
                    Message = $"Row #{item.LineNumber} · {item.Name}: order list requests {totalRequested} ({requestedSummary}), but receipt only has {receiptQty}. Assign the {receiptQty} receipt item(s) manually."
                });
                continue;
            }

            var finalGroups = normalizedGroups.Select(g => new AutoAssignedItemGroup
            {
                Quantity = g.Quantity,
                ParticipantKeys = [.. g.ParticipantKeys],
                IsShared = g.IsShared || g.ParticipantKeys.Count > 1,
                Confidence = g.Confidence,
                NeedsReview = g.NeedsReview,
                MatchedOrderText = g.MatchedOrderText,
                ReviewNote = g.ReviewNote
            }).ToList();

            if (totalRequested < receiptQty)
            {
                var remaining = receiptQty - totalRequested;
                finalGroups.Add(new AutoAssignedItemGroup { Quantity = remaining, ParticipantKeys = [] });
                unresolvedIds.Add(item.Id);
                plan.Exceptions.Add(new AutoAssignmentException
                {
                    Kind = AutoAssignmentExceptionKind.UnassignedReceiptQuantity,
                    ReceiptItemId = item.Id,
                    ReceiptLineNumber = item.LineNumber,
                    ReceiptItemName = item.Name,
                    ReceiptQuantity = receiptQty,
                    AssignedQuantity = totalRequested,
                    Message = $"Row #{item.LineNumber} · {item.Name}: {totalRequested} of {receiptQty} assigned ({remaining} remaining unassigned)."
                });
            }

            foreach (var uncertain in finalGroups.Where(g => g.ParticipantKeys.Count > 0 && g.NeedsReview))
            {
                unresolvedIds.Add(item.Id);
                var who = string.Join(" + ", uncertain.ParticipantKeys.Select(k => participantNames.GetValueOrDefault(k, k)));
                plan.Exceptions.Add(new AutoAssignmentException
                {
                    Kind = AutoAssignmentExceptionKind.AmbiguousItem,
                    ReceiptItemId = item.Id,
                    ReceiptLineNumber = item.LineNumber,
                    ReceiptItemName = item.Name,
                    ParticipantKey = uncertain.ParticipantKeys.Count == 1 ? uncertain.ParticipantKeys[0] : null,
                    ParticipantName = who,
                    OrderedItemName = uncertain.MatchedOrderText,
                    RequestedQuantity = uncertain.Quantity,
                    ReceiptQuantity = receiptQty,
                    Message = string.IsNullOrWhiteSpace(uncertain.ReviewNote)
                        ? $"Row #{item.LineNumber} · {item.Name} matched \"{uncertain.MatchedOrderText ?? item.Name}\" for {who} with low confidence ({uncertain.Confidence:P0}). Verify match."
                        : $"Row #{item.LineNumber} · {item.Name} ({who}): {uncertain.ReviewNote}"
                });
            }

            plan.ItemGroups[item.Id] = finalGroups;
        }

        plan.HasItemAssignments = plan.ItemGroups.Values.Any(groups => groups.Any(g => g.ParticipantKeys.Count > 0));
        plan.UnresolvedItemIds = orderedItems.Where(x => unresolvedIds.Contains(x.Id)).Select(x => x.Id).ToList();
    }

    private static List<AutoAssignedItemGroup> MergeIdenticalGroups(IReadOnlyList<AutoAssignedItemGroup> groups)
    {
        var merged = new List<AutoAssignedItemGroup>();
        foreach (var group in groups)
        {
            var sortedKeys = group.ParticipantKeys.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
            if (sortedKeys.Count == 0 || group.Quantity <= 0) continue;

            var existing = merged.FirstOrDefault(x => x.ParticipantKeys.SequenceEqual(sortedKeys, StringComparer.Ordinal));
            if (existing is not null)
            {
                existing.Quantity += group.Quantity;
                existing.Confidence = Math.Min(existing.Confidence, group.Confidence);
                existing.NeedsReview = existing.NeedsReview || group.NeedsReview;
                if (string.IsNullOrWhiteSpace(existing.ReviewNote)) existing.ReviewNote = group.ReviewNote;
            }
            else
            {
                merged.Add(new AutoAssignedItemGroup
                {
                    Quantity = group.Quantity,
                    ParticipantKeys = sortedKeys,
                    IsShared = group.IsShared || sortedKeys.Count > 1,
                    Confidence = group.Confidence,
                    NeedsReview = group.NeedsReview,
                    MatchedOrderText = group.MatchedOrderText,
                    ReviewNote = group.ReviewNote
                });
            }
        }
        return merged;
    }

    private static void FinalizeMetrics(AutoAssignmentPlan plan, IReadOnlyList<TransactionItem> orderedItems)
    {
        plan.MatchedMemberCount = plan.Participants.Count(x => x.IsMatchedMember);
        plan.GuestCount = plan.Participants.Count(x => !x.IsMatchedMember);
        plan.TotalReceiptItems = orderedItems.Count;

        if (plan.IsNamesOnly)
        {
            plan.HasItemAssignments = false;
            plan.FullyAssignedItemCount = 0;
            plan.UnresolvedItemCount = 0;
            plan.Exceptions = [.. plan.StaticExceptions];
            plan.UnresolvedItemIds = [];
            return;
        }

        var unresolvedSet = plan.UnresolvedItemIds.ToHashSet();
        var fullyAssigned = 0;
        foreach (var item in orderedItems)
        {
            var receiptQty = (int)Math.Max(1, decimal.Truncate(item.Quantity));
            if (unresolvedSet.Contains(item.Id)) continue;
            if (plan.ItemGroups.TryGetValue(item.Id, out var groups) &&
                groups.Count > 0 &&
                groups.All(g => g.Quantity > 0 && g.ParticipantKeys.Count > 0) &&
                groups.Sum(g => g.Quantity) == receiptQty)
            {
                fullyAssigned++;
            }
        }

        plan.FullyAssignedItemCount = fullyAssigned;
        plan.UnresolvedItemCount = orderedItems.Count - fullyAssigned;
    }

    private static WorkspaceMemberCandidate? FindExactUniqueMember(string rawName, IReadOnlyList<WorkspaceMemberCandidate> members)
    {
        var trimmed = rawName.Trim();
        var withoutAt = trimmed.TrimStart('@');

        var byUserName = members.Where(m => string.Equals(m.UserName, withoutAt, StringComparison.OrdinalIgnoreCase)).ToList();
        if (byUserName.Count == 1) return byUserName[0];

        var byEmail = members.Where(m => !string.IsNullOrWhiteSpace(m.Email) &&
                                         string.Equals(m.Email, trimmed, StringComparison.OrdinalIgnoreCase)).ToList();
        if (byEmail.Count == 1) return byEmail[0];

        var normalized = NormalizeForCompare(trimmed);
        var byDisplayName = members.Where(m => string.Equals(NormalizeForCompare(m.DisplayName), normalized, StringComparison.OrdinalIgnoreCase)).ToList();
        if (byDisplayName.Count == 1) return byDisplayName[0];

        return null;
    }

    private static List<WorkspaceMemberCandidate> FindMatchingMembers(string rawName, IReadOnlyList<WorkspaceMemberCandidate> members)
    {
        var normalized = NormalizeForCompare(rawName.TrimStart('@'));
        if (string.IsNullOrWhiteSpace(normalized)) return [];

        var matches = new List<WorkspaceMemberCandidate>();
        foreach (var member in members)
        {
            var normDisplay = NormalizeForCompare(member.DisplayName);
            var normUser = NormalizeForCompare(member.UserName);
            var emailPrefix = string.IsNullOrWhiteSpace(member.Email)
                ? string.Empty
                : NormalizeForCompare(member.Email.Split('@')[0]);
            var firstToken = normDisplay.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;

            if (string.Equals(normDisplay, normalized, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normUser, normalized, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(emailPrefix) && string.Equals(emailPrefix, normalized, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(firstToken) && normalized.Length >= 3 && string.Equals(firstToken, normalized, StringComparison.OrdinalIgnoreCase)))
            {
                matches.Add(member);
            }
        }
        return matches;
    }

    private static string CleanName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var stripped = LeadingListMarkerRegex().Replace(value.Trim(), string.Empty);
        stripped = MultiWhitespaceRegex().Replace(stripped.Trim(), " ");
        return stripped.Length <= 90 ? stripped : stripped[..90].Trim();
    }

    private static string NormalizeForCompare(string value)
        => MultiWhitespaceRegex().Replace(value.Trim(), " ").ToLowerInvariant();

    private static string SanitizeRef(string value)
    {
        var chars = value.Where(char.IsLetterOrDigit).ToArray();
        return chars.Length > 0 ? new string(chars).ToLowerInvariant() : Guid.NewGuid().ToString("N")[..8];
    }
}
