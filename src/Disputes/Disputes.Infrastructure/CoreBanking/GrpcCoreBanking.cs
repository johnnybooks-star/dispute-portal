using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;
using Grpc.Core;
using Polly;
using Polly.CircuitBreaker;
using Polly.Timeout;
using Proto = DisputePortal.Contracts.CoreBanking.V1;

namespace DisputePortal.Disputes.Infrastructure.CoreBanking;

/// <summary>
/// Core banking over gRPC (contract: core_banking.proto, v1), wrapped in <see cref="CoreBankingResilience"/>. "Not
/// found" comes back as null; anything that stops an answer arriving comes back as
/// <see cref="CoreBankingUnavailableException"/>, which the API turns into a clear "try again shortly".
/// </summary>
internal sealed class GrpcCoreBanking(Proto.CoreBanking.CoreBankingClient client, ResiliencePipeline pipeline) : ICoreBanking
{
    public async Task<CustomerProfile?> FindCustomerAsync(Guid customerId, CancellationToken cancellationToken)
    {
        var customer = await CallAsync(
            async token => await client.GetCustomerAsync(new Proto.GetCustomerRequest { CustomerId = customerId.ToString() }, cancellationToken: token),
            cancellationToken);
        return customer is null ? null : new CustomerProfile(Guid.Parse(customer.CustomerId), customer.FirstName);
    }

    public async Task<IReadOnlyList<TransactionSnapshot>> ListTransactionsAsync(Guid customerId, CancellationToken cancellationToken)
    {
        var response = await CallAsync(
            async token => await client.ListTransactionsAsync(new Proto.ListTransactionsRequest { CustomerId = customerId.ToString() }, cancellationToken: token),
            cancellationToken);
        return response is null ? [] : [.. response.Transactions.Select(ToSnapshot)];
    }

    public async Task<TransactionSnapshot?> FindTransactionAsync(Guid customerId, string transactionId, CancellationToken cancellationToken)
    {
        var transaction = await CallAsync(
            async token => await client.GetTransactionAsync(
                new Proto.GetTransactionRequest { CustomerId = customerId.ToString(), TransactionId = transactionId }, cancellationToken: token),
            cancellationToken);
        return transaction is null ? null : ToSnapshot(transaction);
    }

    /// <summary>Runs one call through the pipeline: null for NOT_FOUND, and one exception for "no answer".</summary>
    private async Task<T?> CallAsync<T>(Func<CancellationToken, ValueTask<T>> call, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            return await pipeline.ExecuteAsync(
                async attempt =>
                {
                    try
                    {
                        return await call(attempt);
                    }
                    catch (Exception e) when (attempt.IsCancellationRequested && e is OperationCanceledException or RpcException)
                    {
                        // Once this attempt's time is up, whatever comes back (gRPC's own cancellation, or the server's
                        // CANCELLED reply racing it) means the attempt timed out. Carrying the attempt's token lets the
                        // pipeline see that, and retry.
                        throw new OperationCanceledException("The attempt timed out.", e, attempt);
                    }
                },
                cancellationToken);
        }
        catch (RpcException e) when (e.StatusCode == StatusCode.NotFound)
        {
            return null;
        }
        catch (Exception e) when (e is BrokenCircuitException or TimeoutRejectedException or HttpRequestException or RpcException
            || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // The caller giving up (the client closed the page) is not an outage, so that cancellation passes through.
            throw new CoreBankingUnavailableException("Core banking did not answer.", e);
        }
    }

    /// <summary>
    /// The contract's transaction as the domain's. A value this version doesn't know means core banking is newer than
    /// the portal, so it is reported as unavailable rather than guessed at.
    /// </summary>
    private static TransactionSnapshot ToSnapshot(Proto.Transaction t) => new(
        t.TransactionId,
        t.AccountId,
        new Money(t.AmountMinor, t.Currency),
        t.Direction switch
        {
            Proto.TransactionDirection.Debit => TransactionDirection.Debit,
            Proto.TransactionDirection.Credit => TransactionDirection.Credit,
            _ => throw Unknown(nameof(t.Direction), t.Direction),
        },
        t.Channel switch
        {
            Proto.TransactionChannel.Card => TransactionChannel.Card,
            Proto.TransactionChannel.Eft => TransactionChannel.Eft,
            Proto.TransactionChannel.DebitOrder => TransactionChannel.DebitOrder,
            Proto.TransactionChannel.Atm => TransactionChannel.Atm,
            Proto.TransactionChannel.InternalTransfer => TransactionChannel.InternalTransfer,
            _ => throw Unknown(nameof(t.Channel), t.Channel),
        },
        t.Status switch
        {
            Proto.TransactionStatus.Pending => TransactionStatus.Pending,
            Proto.TransactionStatus.Posted => TransactionStatus.Posted,
            _ => throw Unknown(nameof(t.Status), t.Status),
        },
        t.OccurredAt.ToDateTimeOffset(),
        t.MerchantName,
        string.IsNullOrEmpty(t.CardLast4) ? null : t.CardLast4);

    private static CoreBankingUnavailableException Unknown(string field, object value) =>
        new($"Core banking sent a {field} this version doesn't know: {value}.");
}
