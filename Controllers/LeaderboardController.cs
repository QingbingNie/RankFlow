using Microsoft.AspNetCore.Mvc;
using RankFlow.Services;

namespace RankFlow.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class LeaderboardController : ControllerBase
    {
        private readonly IHashLeaderboard _leaderboard;

        public LeaderboardController(IHashLeaderboard leaderboard)
        {
            _leaderboard = leaderboard;
        }

        [HttpPost("customer/{customerId}/score/{score}")]
        public IActionResult UpdateScore(long customerId, decimal score)
        {
            try
            {
                var result = _leaderboard.UpdateScore(customerId, score);
                return Ok(new { Score = result });
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ex.Message);
            }
        }

        [HttpGet("customer/{customerId}/rank")]
        public IActionResult GetCustomerRank(long customerId)
        {
            var rank = _leaderboard.GetCustomerRank(customerId);
            if (rank == null) return NotFound();
            return Ok(rank);
        }

        [HttpGet("range")]
        public IActionResult GetLeaderboardRange(
            [FromQuery] int start = 1,
            [FromQuery] int end = 25)
        {
            try
            {
                var result = _leaderboard.GetLeaderboardRange(start, end);
                return Ok(result);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(ex.Message);
            }
        }

        [HttpGet("customer/{customerId}/neighbors")]
        public IActionResult GetCustomerNeighbors(
            long customerId,
            [FromQuery] int high = 2,
            [FromQuery] int low = 2)
        {
            try
            {
                var result = _leaderboard.GetCustomerWithNeighbors(customerId, high, low);
                return Ok(result);
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(ex.Message);
            }
        }
    }
}
