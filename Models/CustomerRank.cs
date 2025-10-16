namespace RankFlow.Models
{
    public class CustomerRank
    {
        public long CustomerId { get; set; }
        public decimal Score { get; set; }
        public int Rank { get; set; }
    }
}
