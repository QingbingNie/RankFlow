using RankFlow.Models;

namespace RankFlow.Services
{
    public interface IHashLeaderboard
    {
        decimal UpdateScore(long customerId, decimal scoreDelta);
        CustomerRank GetCustomerRank(long customerId);
        List<CustomerRank> GetLeaderboardRange(int start, int end);
        List<CustomerRank> GetCustomerWithNeighbors(long customerId, int high, int low);
    }
}
