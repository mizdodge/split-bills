using System.Text.Json.Serialization;

namespace Splitbill.Models;

public sealed class ReceiptAiResult
{
    [JsonPropertyName("schemaVersion")] public string SchemaVersion { get; set; } = "2.0";
    [JsonPropertyName("merchantName")] public string? MerchantName { get; set; }
    [JsonPropertyName("transactionDate")] public string? TransactionDate { get; set; }
    [JsonPropertyName("currency")] public string Currency { get; set; } = "IDR";
    [JsonPropertyName("items")] public List<ReceiptItemAiResult> Items { get; set; } = [];
    [JsonPropertyName("charges")] public List<ReceiptChargeAiResult> Charges { get; set; } = [];
    [JsonPropertyName("subtotal")] public decimal Subtotal { get; set; }
    [JsonPropertyName("discount")] public decimal Discount { get; set; }
    [JsonPropertyName("tax")] public decimal Tax { get; set; }
    [JsonPropertyName("serviceCharge")] public decimal ServiceCharge { get; set; }
    [JsonPropertyName("grandTotal")] public decimal GrandTotal { get; set; }
    [JsonPropertyName("confidence")] public decimal Confidence { get; set; }
    [JsonPropertyName("needsReview")] public bool NeedsReview { get; set; }
    [JsonPropertyName("warnings")] public List<string> Warnings { get; set; } = [];
}

public sealed class ReceiptChargeAiResult
{
    [JsonPropertyName("label")] public string Label { get; set; } = string.Empty;
    [JsonPropertyName("amount")] public decimal Amount { get; set; }
    [JsonPropertyName("operation")] public string Operation { get; set; } = "add";
}

public sealed class ReceiptItemAiResult
{
    [JsonPropertyName("lineNumber")] public int LineNumber { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("quantity")] public decimal Quantity { get; set; }
    [JsonPropertyName("unitPrice")] public decimal UnitPrice { get; set; }
    [JsonPropertyName("totalPrice")] public decimal TotalPrice { get; set; }
    [JsonPropertyName("confidence")] public decimal Confidence { get; set; }
}

public sealed class PaymentProofAiResult
{
    [JsonPropertyName("schemaVersion")] public string SchemaVersion { get; set; } = "1.0";
    [JsonPropertyName("amount")] public decimal? Amount { get; set; }
    [JsonPropertyName("currency")] public string Currency { get; set; } = "IDR";
    [JsonPropertyName("transferDate")] public string? TransferDate { get; set; }
    [JsonPropertyName("referenceNumber")] public string? ReferenceNumber { get; set; }
    [JsonPropertyName("senderName")] public string? SenderName { get; set; }
    [JsonPropertyName("recipientName")] public string? RecipientName { get; set; }
    [JsonPropertyName("confidence")] public decimal Confidence { get; set; }
    [JsonPropertyName("needsReview")] public bool NeedsReview { get; set; }
    [JsonPropertyName("warnings")] public List<string> Warnings { get; set; } = [];
}

public sealed record WorkspaceMemberCandidate(
    string MemberId,
    string DisplayName,
    string UserName,
    string? Email = null);

public sealed class ReceiptWithOrderListAiResult
{
    [JsonPropertyName("schemaVersion")] public string SchemaVersion { get; set; } = "1.0";
    [JsonPropertyName("receipt")] public ReceiptAiResult Receipt { get; set; } = new();
    [JsonPropertyName("orderList")] public OrderListAssignmentAiResult OrderList { get; set; } = new();
}

public sealed class OrderListAssignmentAiResult
{
    [JsonPropertyName("schemaVersion")] public string SchemaVersion { get; set; } = "1.0";
    [JsonPropertyName("isNamesOnly")] public bool IsNamesOnly { get; set; }
    [JsonPropertyName("participants")] public List<OrderListParticipantAiResult> Participants { get; set; } = [];
    [JsonPropertyName("assignments")] public List<OrderListLineAssignmentAiResult> Assignments { get; set; } = [];
    [JsonPropertyName("unmatchedOrders")] public List<OrderListUnmatchedOrderAiResult> UnmatchedOrders { get; set; } = [];
    [JsonPropertyName("ambiguousItems")] public List<OrderListAmbiguityAiResult> AmbiguousItems { get; set; } = [];
    [JsonPropertyName("warnings")] public List<string> Warnings { get; set; } = [];
}

public sealed class OrderListParticipantAiResult
{
    [JsonPropertyName("participantRef")] public string ParticipantRef { get; set; } = string.Empty;
    [JsonPropertyName("rawName")] public string RawName { get; set; } = string.Empty;
    [JsonPropertyName("matchedMemberId")] public string? MatchedMemberId { get; set; }
    [JsonPropertyName("candidateMemberIds")] public List<string> CandidateMemberIds { get; set; } = [];
    [JsonPropertyName("matchConfidence")] public decimal MatchConfidence { get; set; }
    [JsonPropertyName("isAmbiguousIdentity")] public bool IsAmbiguousIdentity { get; set; }
    [JsonPropertyName("identityNote")] public string? IdentityNote { get; set; }
}

public sealed class OrderListLineAssignmentAiResult
{
    [JsonPropertyName("receiptLineNumber")] public int ReceiptLineNumber { get; set; }
    [JsonPropertyName("quantity")] public int Quantity { get; set; }
    [JsonPropertyName("participantRefs")] public List<string> ParticipantRefs { get; set; } = [];
    [JsonPropertyName("isShared")] public bool IsShared { get; set; }
    [JsonPropertyName("matchedOrderText")] public string? MatchedOrderText { get; set; }
    [JsonPropertyName("confidence")] public decimal Confidence { get; set; }
    [JsonPropertyName("needsReview")] public bool NeedsReview { get; set; }
    [JsonPropertyName("reviewNote")] public string? ReviewNote { get; set; }
}

public sealed class OrderListUnmatchedOrderAiResult
{
    [JsonPropertyName("participantRef")] public string ParticipantRef { get; set; } = string.Empty;
    [JsonPropertyName("orderedItemName")] public string OrderedItemName { get; set; } = string.Empty;
    [JsonPropertyName("orderedQuantity")] public int OrderedQuantity { get; set; } = 1;
    [JsonPropertyName("reason")] public string Reason { get; set; } = string.Empty;
}

public sealed class OrderListAmbiguityAiResult
{
    [JsonPropertyName("participantRef")] public string? ParticipantRef { get; set; }
    [JsonPropertyName("orderedItemName")] public string OrderedItemName { get; set; } = string.Empty;
    [JsonPropertyName("orderedQuantity")] public int OrderedQuantity { get; set; } = 1;
    [JsonPropertyName("candidateReceiptLineNumbers")] public List<int> CandidateReceiptLineNumbers { get; set; } = [];
    [JsonPropertyName("reason")] public string Reason { get; set; } = string.Empty;
}
