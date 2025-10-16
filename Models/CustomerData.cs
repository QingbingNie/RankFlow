namespace RankFlow.Models
{
    public class CustomerData
    {
        public long CustomerId { get; set; }
        public decimal Score { get; set; }
        public int ScaledScore => (int)(Score * 100); // scale by 100 to handle decimals
    }
}
