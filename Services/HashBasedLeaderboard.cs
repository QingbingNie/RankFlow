using RankFlow.Models;
using System.Collections.Concurrent;
using System.Linq;

namespace RankFlow.Services
{
    /* 
     * my idea is to use a hash-based  approach to segment customers into different buckets based on their scores.
     */

    public class HashBasedLeaderboard : IHashLeaderboard
    {
        // key: customerId, value: CustomerData
        private readonly ConcurrentDictionary<long, CustomerData> _customerData;

        // record the location of each customer: (hash, bucket)
        // key: customerId, value: (hash, bucket)
        private readonly ConcurrentDictionary<long, (int hash, RankBucket bucket)> _customerLocation;

        // key: hash which is calulated from score,
        // value: SortedList of buckets in that hash segment (sorted by MinScore) (key: MinScore, value: RankBucket)
        private readonly ConcurrentDictionary<int, SortedList<decimal, RankBucket>> _hashToBuckets;

        // cache the count of customers in each hash segment
        // key: hash, value: count of customers in that hash segment
        private readonly ConcurrentDictionary<int, int> _hashCustomerCount;

        private readonly ReaderWriterLockSlim _bucketsLock;
        private int _nextBucketId;
        private int _nextStartRank;
        private const int InitialBucketCapacity = 1000;
        private const int BucketCapacity = 1000;

        // map score to bucket hash
        private int ScoreToBucketHash(decimal score)
        {
            // 1 bucket for every 2 score range, so initial closed to 1000 buckets cover -1000 to 1000
            int scaledScore = (int)(score * 100);
            return scaledScore / 200; // 200 = 2 * 100
        }

        public HashBasedLeaderboard()
        {
            _customerData = new ConcurrentDictionary<long, CustomerData>();
            _customerLocation = new ConcurrentDictionary<long, (int hash, RankBucket bucket)>(); 
            _hashToBuckets = new ConcurrentDictionary<int, SortedList<decimal, RankBucket>>();
            _hashCustomerCount = new ConcurrentDictionary<int, int>();

            _bucketsLock = new ReaderWriterLockSlim();
            _nextBucketId = 0;
            _nextStartRank = 1;
        }

        #region Business Methods

        public decimal UpdateScore(long customerId, decimal scoreDelta)
        {
            // validate
            if (scoreDelta < -1000 || scoreDelta > 1000)
                throw new ArgumentException("Score delta must be between -1000 and 1000");

            decimal newScore = 0;
            var newCustomer = _customerData.AddOrUpdate(customerId,
                id => {
                    newScore = scoreDelta;
                    return new CustomerData { CustomerId = id, Score = scoreDelta };
                },
                (id, existing) => 
                {

                    var updatedScore = Math.Clamp(existing.Score + scoreDelta, -1000, 1000);
                    if (existing.Score == updatedScore)
                    {
                        newScore = existing.Score;
                        return existing; 
                    }
                    newScore = updatedScore;
                    return new CustomerData { CustomerId = id, Score = updatedScore };
                });

            // update new rank in buckets
            UpdateCustomerBucket(newCustomer);

            return newScore;
        }
        // calculate the rank of a specific customer
        public CustomerRank GetCustomerRank(long customerId)
        {
            if (!_customerLocation.TryGetValue(customerId, out var location) ||
                !_customerData.TryGetValue(customerId, out var customer))
            {
                return null;
            }

            var bucket = location.bucket;
            int hash = location.hash;

            bucket.Lock.EnterReadLock();
            try
            {
                int bucketPosition = bucket.GetCustomerPosition(customerId);
                if (bucketPosition == -1) return null;

                // get count of customers in all higher hash segments
                int precedingCount = CalculatePrecedingCustomerCount(hash);

                // calculate count of customers whose score are higher in the same hash segment
                int sameHashPreceding = CalculateSameHashPrecedingCount(hash, bucket, bucketPosition);

                return new CustomerRank
                {
                    CustomerId = customerId,
                    Score = customer.Score,
                    Rank = precedingCount + sameHashPreceding + 1
                };
            }
            finally
            {
                bucket.Lock.ExitReadLock();
            }
        }
        // get a range of customers by rank
        public List<CustomerRank> GetLeaderboardRange(int start, int end)
        {
            if (start < 1 || end < start)
                throw new ArgumentException("Invalid range");

            var result = new List<CustomerRank>();
            int remaining = end - start + 1;
            int currentGlobalRank = 1;

            // order hashes descending to get high score first
            var sortedHashes = _hashToBuckets.Keys.OrderByDescending(h => h).ToList();

            foreach (int hash in sortedHashes)
            {
                if (remaining <= 0) break;

                if (!_hashToBuckets.TryGetValue(hash, out var bucketList))
                    continue;

                // foreach bucket in ascending order of MinScore (which means descending order of score)
                foreach (var bucket in bucketList.Values)
                {
                    if (remaining <= 0) break;

                    bucket.Lock.EnterReadLock();
                    try
                    {
                        // check if this bucket is within the requested range
                        int bucketStartRank = currentGlobalRank;
                        int bucketEndRank = currentGlobalRank + bucket.Customers.Count - 1;

                        if (bucketEndRank < start)
                        {
                            // bucket is completely before the requested range, skip
                            currentGlobalRank += bucket.Customers.Count;
                            continue;
                        }

                        if (bucketStartRank > end)
                        {
                            // bucket is completely after the requested range, we are done
                            break;
                        }

                        // calculate the local start and end index within this bucket 
                        int startIndex = Math.Max(0, start - currentGlobalRank);
                        int endIndex = Math.Min(bucket.Customers.Count - 1, end - currentGlobalRank);

                        for (int i = startIndex; i <= endIndex; i++)
                        {
                            var customer = bucket.Customers.Values[i];
                            result.Add(new CustomerRank
                            {
                                CustomerId = customer.CustomerId,
                                Score = customer.Score,
                                Rank = currentGlobalRank + i
                            });
                            remaining--;
                        }

                        currentGlobalRank += bucket.Customers.Count;
                    }
                    finally
                    {
                        bucket.Lock.ExitReadLock();
                    }
                }
            }

            return result;
        }

        public List<CustomerRank> GetCustomerWithNeighbors(long customerId, int high, int low)
        {
            var customerRank = GetCustomerRank(customerId);
            if (customerRank == null)
                throw new KeyNotFoundException("Customer not found");

            int startRank = Math.Max(1, customerRank.Rank - high);
            int endRank = customerRank.Rank + low;

            return GetLeaderboardRange(startRank, endRank);
        }

        #endregion

        #region Helper Methods
        private void UpdateCustomerBucket(CustomerData customer)
        {
            int bucketHash = ScoreToBucketHash(customer.Score);


            // find or create target bucket
            var targetBucket = FindOrCreateTargetBucket(customer.Score, bucketHash);


            // if target bucket is same as old bucket, we still need to remove and re-insert to update position
            if (_customerLocation.TryGetValue(customer.CustomerId, out var oldLocation))
            {
                var oldHash = oldLocation.hash;
                var oldBucket = oldLocation.bucket;

                if (oldBucket != targetBucket)
                {
                    // remove from old bucket
                    oldBucket.Lock.EnterWriteLock();
                    try
                    {
                        oldBucket.RemoveCustomer(customer.CustomerId);
                        UpdateHashCustomerCount(oldHash, -1); 
                    }
                    finally
                    {
                        oldBucket.Lock.ExitWriteLock();
                    }

                    // clean up empty old bucket
                    if (oldBucket.Customers.Count == 0)
                    {
                        RemoveEmptyBucket(oldHash, oldBucket);
                    }
                }
            }

            targetBucket.Lock.EnterWriteLock();
            try
            {
                // remove from target bucket if already exists (update case)
                targetBucket.RemoveCustomer(customer.CustomerId);

                // insert into target bucket
                targetBucket.InsertCustomer(-1, customer);

                // update customer location
                _customerLocation[customer.CustomerId] = (bucketHash, targetBucket);

                // update hash customer count
                UpdateHashCustomerCount(bucketHash, 1);

                // check if need to split
                if (targetBucket.NeedsSplit)
                {
                    SplitBucket(targetBucket, bucketHash);
                }
            }
            finally
            {
                targetBucket.Lock.ExitWriteLock();
            }
        }

        // find or create target bucket based on score and hash
        private RankBucket FindOrCreateTargetBucket(decimal score, int hash)
        {
            // get or create bucket list for this hash
            var bucketList = _hashToBuckets.GetOrAdd(hash,
                h => new SortedList<decimal, RankBucket>());

            // find a existing bucket in bucketList 
            foreach (var bucket in bucketList.Values)
            {
                if (score >= bucket.MinScore && score <= bucket.MaxScore)
                {
                    return bucket;
                }
            }

            // No existing bucket found, create a new one
            decimal minScore = hash * 2m; // every bucket covers 2 score range
            decimal maxScore = minScore + 2m;

            var newBucket = new RankBucket(
                Interlocked.Increment(ref _nextBucketId),
                Interlocked.Add(ref _nextStartRank, BucketCapacity),
                BucketCapacity,
                minScore,
                maxScore);

            // add to bucket list
            bucketList.Add(minScore, newBucket);

            return newBucket;
        }

        // split a bucket into two when it exceeds capacity
        private void SplitBucket(RankBucket oldBucket, int currentHash)
        {
            if (!oldBucket.NeedsSplit) return;

            // get the bucket list for the current score range
            if (!_hashToBuckets.TryGetValue(currentHash, out var bucketList))
                return;

            // calculate mid score
            decimal midScore = (oldBucket.MinScore + oldBucket.MaxScore) / 2;

            // create two new buckets
            var bucket1 = new RankBucket(_nextBucketId++, oldBucket.StartRank, BucketCapacity, oldBucket.MinScore, midScore);
            var bucket2 = new RankBucket(_nextBucketId++, oldBucket.StartRank + BucketCapacity, BucketCapacity, midScore, oldBucket.MaxScore);

            var customersToRedistribute = oldBucket.Customers.ToList();
            oldBucket.Customers.Clear();

            // redistribute customers
            foreach (var customer in customersToRedistribute)
            {
                var targetBucket = customer.Value.Score < midScore ? bucket2 : bucket1; // high score in bucket1

                targetBucket.Lock.EnterWriteLock();
                try
                {
                    targetBucket.InsertCustomer(-1, customer.Value);
                    _customerLocation[customer.Value.CustomerId] = (currentHash, targetBucket);
                }
                finally
                {
                    targetBucket.Lock.ExitWriteLock();
                }
            }

            // replace old bucket with new buckets in the bucket list
            bucketList.Remove(oldBucket.MinScore);
            bucketList.Add(bucket1.MinScore, bucket1);
            bucketList.Add(bucket2.MinScore, bucket2);

            // update hash customer count
            _hashCustomerCount.AddOrUpdate(currentHash, bucket1.Customers.Count + bucket2.Customers.Count,
                (key, oldValue) => bucket1.Customers.Count + bucket2.Customers.Count);
        }

        // update the customer count for a specific hash segment
        private void UpdateHashCustomerCount(int hash, int delta)
        {
            _hashCustomerCount.AddOrUpdate(hash, delta, (key, oldCount) => oldCount + delta);
        }

        // remove empty bucket from hash segment
        private void RemoveEmptyBucket(int hash, RankBucket bucket)
        {
            if (_hashToBuckets.TryGetValue(hash, out var bucketList))
            {
                bucketList.Remove(bucket.MinScore);
                if (bucketList.Count == 0)
                {
                    _hashToBuckets.TryRemove(hash, out _);
                    _hashCustomerCount.TryRemove(hash, out _);
                }
            }
        }

        // get count of customers in all higher hash segments
        private int CalculatePrecedingCustomerCount(int currentHash)
        {
            int total = 0;
            foreach (var hashEntry in _hashToBuckets)
            {
                // higher hash means higher score
                if (hashEntry.Key > currentHash) 
                {
                    if (_hashCustomerCount.TryGetValue(hashEntry.Key, out int count))
                    {
                        total += count;
                    }
                }
            }
            return total;
        }

        // get count of customers whose score are higher in the same hash segment
        private int CalculateSameHashPrecedingCount(int hash, RankBucket targetBucket, int bucketPosition)
        {
            if (!_hashToBuckets.TryGetValue(hash, out var bucketList))
                return 0;

            int precedingCount = 0;

            // find the position of target bucket in the bucket list which is from split operation
            foreach (var bucket in bucketList.Values)
            {
                if (bucket == targetBucket)
                {
                    // add the position within the target bucket
                    precedingCount += bucketPosition;
                    break;
                }
                else
                {
                    // add all customers in the preceding buckets
                    precedingCount += bucket.Customers.Count;
                }
            }

            return precedingCount;
        }

        #endregion

    }
}
