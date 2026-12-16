using DisputePortal.Contracts.CoreBanking.V1;
using DisputePortal.Disputes.Infrastructure.CoreBanking;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.Extensions.Options;
using Domain = DisputePortal.Disputes.Domain;
using Proto = DisputePortal.Contracts.CoreBanking.V1;

namespace DisputePortal.BankSimulator;

/// <summary>
/// Core banking over gRPC, answered from the same fictional ledger the single-container demo uses in-process, so the
/// full stack and the demo show the same client and transactions. Faults from <see cref="ChaosOptions"/> are applied
/// before every answer.
/// </summary>
public sealed class CoreBankingService(SimulatedCoreBanking ledger, IOptionsMonitor<ChaosOptions> chaos, ChaosState state) : CoreBanking.CoreBankingBase
{
    public override async Task<Customer> GetCustomer(GetCustomerRequest request, ServerCallContext context)
    {
        await ApplyChaosAsync(context.CancellationToken);
        var profile = await ledger.FindCustomerAsync(CustomerId(request.CustomerId), context.CancellationToken)
            ?? throw new RpcException(new Status(StatusCode.NotFound, "No such customer."));
        return new Customer { CustomerId = profile.CustomerId.ToString(), FirstName = profile.FirstName };
    }

    public override async Task<ListTransactionsResponse> ListTransactions(ListTransactionsRequest request, ServerCallContext context)
    {
        await ApplyChaosAsync(context.CancellationToken);
        var transactions = await ledger.ListTransactionsAsync(CustomerId(request.CustomerId), context.CancellationToken);
        var response = new ListTransactionsResponse();
        response.Transactions.AddRange(transactions.Select(ToMessage));
        return response;
    }

    public override async Task<Transaction> GetTransaction(GetTransactionRequest request, ServerCallContext context)
    {
        await ApplyChaosAsync(context.CancellationToken);
        var transaction = await ledger.FindTransactionAsync(CustomerId(request.CustomerId), request.TransactionId, context.CancellationToken)
            ?? throw new RpcException(new Status(StatusCode.NotFound, "No such transaction for this customer."));
        return ToMessage(transaction);
    }

    private async Task ApplyChaosAsync(CancellationToken cancellationToken)
    {
        var options = chaos.CurrentValue;
        var call = state.Next();
        if (call <= options.FailFirstCalls)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "Simulated outage."));
        }

        if (options.LatencyMilliseconds > 0)
        {
            try
            {
                await Task.Delay(options.LatencyMilliseconds, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The caller gave up while we were being slow: answer as a gRPC server does, not with an unknown error.
                throw new RpcException(new Status(StatusCode.Cancelled, "The caller cancelled."));
            }
        }

        // A share of calls in a million; the project's rules ask for the cryptographic generator everywhere.
        if (options.FailureRate > 0 && System.Security.Cryptography.RandomNumberGenerator.GetInt32(1_000_000) < options.FailureRate * 1_000_000)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "Simulated outage."));
        }
    }

    private static Guid CustomerId(string value) =>
        Guid.TryParse(value, out var id) ? id : throw new RpcException(new Status(StatusCode.InvalidArgument, "customer_id must be a UUID."));

    private static Transaction ToMessage(Domain.TransactionSnapshot t) => new()
    {
        TransactionId = t.TransactionId,
        AccountId = t.AccountId,
        AmountMinor = t.Amount.Minor,
        Currency = t.Amount.Currency,
        Direction = t.Direction switch
        {
            Domain.TransactionDirection.Debit => Proto.TransactionDirection.Debit,
            Domain.TransactionDirection.Credit => Proto.TransactionDirection.Credit,
            _ => Proto.TransactionDirection.Unspecified,
        },
        Channel = t.Channel switch
        {
            Domain.TransactionChannel.Card => Proto.TransactionChannel.Card,
            Domain.TransactionChannel.Eft => Proto.TransactionChannel.Eft,
            Domain.TransactionChannel.DebitOrder => Proto.TransactionChannel.DebitOrder,
            Domain.TransactionChannel.Atm => Proto.TransactionChannel.Atm,
            Domain.TransactionChannel.InternalTransfer => Proto.TransactionChannel.InternalTransfer,
            _ => Proto.TransactionChannel.Unspecified,
        },
        Status = t.Status switch
        {
            Domain.TransactionStatus.Pending => Proto.TransactionStatus.Pending,
            Domain.TransactionStatus.Posted => Proto.TransactionStatus.Posted,
            _ => Proto.TransactionStatus.Unspecified,
        },
        OccurredAt = Timestamp.FromDateTimeOffset(t.OccurredAt),
        MerchantName = t.MerchantName,
        CardLast4 = t.CardLast4 ?? string.Empty,
    };
}
