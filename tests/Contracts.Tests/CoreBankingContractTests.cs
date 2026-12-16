using DisputePortal.Contracts.CoreBanking.V1;
using Google.Protobuf.Reflection;

namespace DisputePortal.Contracts.Tests;

/// <summary>
/// core_banking.proto v1 only ever grows: a field keeps its number and type for good, and a number is never reused.
/// Renaming or renumbering a field breaks every caller that was built against v1, so this fails first. A new field
/// is added to the list below; a breaking change goes into a v2 package instead.
/// </summary>
public sealed class CoreBankingContractTests
{
    private static readonly string[] Published =
    [
        "Customer.customer_id = 1 String",
        "Customer.first_name = 2 String",
        "GetCustomerRequest.customer_id = 1 String",
        "GetTransactionRequest.customer_id = 1 String",
        "GetTransactionRequest.transaction_id = 2 String",
        "ListTransactionsRequest.customer_id = 1 String",
        "ListTransactionsResponse.transactions = 1 Message",
        "Transaction.account_id = 2 String",
        "Transaction.amount_minor = 3 Int64",
        "Transaction.card_last4 = 10 String",
        "Transaction.channel = 6 Enum",
        "Transaction.currency = 4 String",
        "Transaction.direction = 5 Enum",
        "Transaction.merchant_name = 9 String",
        "Transaction.occurred_at = 8 Message",
        "Transaction.status = 7 Enum",
        "Transaction.transaction_id = 1 String",
    ];

    [Fact]
    public void Every_published_field_keeps_its_number_and_type()
    {
        var current = CoreBankingReflection.Descriptor.MessageTypes
            .SelectMany(m => m.Fields.InDeclarationOrder().Select(f => $"{m.Name}.{f.Name} = {f.FieldNumber} {f.FieldType}"))
            .ToHashSet(StringComparer.Ordinal);

        Published.Where(f => !current.Contains(f)).ShouldBeEmpty();
    }

    [Fact]
    public void The_contract_is_versioned_by_its_package()
    {
        CoreBankingReflection.Descriptor.Package.ShouldBe("disputeportal.corebanking.v1");
    }

    [Fact]
    public void Every_enum_starts_with_an_unspecified_zero_so_a_missing_value_is_never_mistaken_for_a_real_one()
    {
        CoreBankingReflection.Descriptor.EnumTypes.ShouldAllBe(e => e.FindValueByNumber(0).Name.EndsWith("_UNSPECIFIED", StringComparison.Ordinal));
    }
}
