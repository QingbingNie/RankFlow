namespace RankFlow.Models
{
    public class RankBucket
    {
        public int BucketId { get; set; }
        public int StartRank { get; set; }
        public int Capacity { get; set; }
        // min score in this bucket
        public decimal MinScore { get; set; }
        // max score in this bucket
        public decimal MaxScore { get; set; }
        // O(log n) but list is  O(n)
        public SortedList<(decimal Score, long CustomerId), CustomerData> Customers { get; set; }
        public ReaderWriterLockSlim Lock { get; set; }

        // sort by score desc, id asc in the bucket
        public RankBucket(int bucketId, int startRank, int capacity, decimal minScore, decimal maxScore)
        {
            BucketId = bucketId;
            StartRank = startRank;
            Capacity = capacity;
            Customers = new SortedList<(decimal, long), CustomerData>(Comparer<(decimal, long)>.Create(
         (a, b) => b.Item1 != a.Item1 ? b.Item1.CompareTo(a.Item1) : a.Item2.CompareTo(b.Item2)
     ));
            Lock = new ReaderWriterLockSlim();
            MinScore = minScore;
            MaxScore = maxScore;
        }

        public int CustomerCount => Customers.Count;

        // split needed if over capacity
        public bool NeedsSplit => CustomerCount > Capacity;

       
        public void InsertCustomer(int position, CustomerData customer)
        {
            Customers[(customer.Score, customer.CustomerId)] = customer;
        }

        // 
        public bool RemoveCustomer(long customerId)
        {
            var key = Customers.Keys.FirstOrDefault(k => k.CustomerId == customerId);
            if (Customers.ContainsKey(key))
                return Customers.Remove(key);
            return false;
        }

        // get customer position in the bucket, -1 if not found
        public int GetCustomerPosition(long customerId)
        {
            int index = 0;
            foreach (var kv in Customers)
            {
                if (kv.Key.CustomerId == customerId)
                    return index;
                index++;
            }
            return -1;
        }
    }
}
