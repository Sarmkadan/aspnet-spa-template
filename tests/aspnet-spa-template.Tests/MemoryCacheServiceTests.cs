#nullable enable
using System.Collections;
using System.Reflection;
using AspNetSpaTemplate.Caching;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace AspNetSpaTemplate.Tests;

/// <summary>
/// Contains unit tests for the <see cref="MemoryCacheService"/> class.
/// </summary>
public sealed class MemoryCacheServiceTests
{
	private readonly Mock<ILogger<MemoryCacheService>> _mockLogger;
	internal readonly MemoryCacheService _cacheService;

	/// <summary>
	/// Gets or sets a test identifier.
	/// </summary>
	public int Id { get; set; }

	/// <summary>
	/// Gets or sets a test name.
	/// </summary>
	public string? Name { get; set; }

	public override string ToString() => $"MemoryCacheServiceTests {{ Id = {Id}, Name = {Name} }}";

	/// <summary>
	/// Initializes a new instance of the <see cref="MemoryCacheServiceTests"/> class.
	/// </summary>
	public MemoryCacheServiceTests()
	{
		_mockLogger = new Mock<ILogger<MemoryCacheService>>();
		_cacheService = new MemoryCacheService(_mockLogger.Object);
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.GetAsync{T}"/> returns the cached value when the key exists.
	/// </summary>
	[Fact]
	public async Task GetAsync_WithExistingKey_ReturnsValue()
	{
		_mockLogger.Object.LogInformation("GetAsync_WithExistingKey_ReturnsValue started with key: {Key}", "test:key");
		// Arrange
		var key = "test:key";
		var value = new TestData { Id = 1, Name = "Test" };
		await _cacheService.SetAsync(key, value);

		// Act
		var result = await _cacheService.GetAsync<TestData>(key);

		// Assert
		result.Should().NotBeNull();
		result?.Name.Should().Be("Test");
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.GetAsync{T}"/> returns null when the key does not exist.
	/// </summary>
	[Fact]
	public async Task GetAsync_WithNonExistingKey_ReturnsNull()
	{
		_mockLogger.Object.LogInformation("GetAsync_WithNonExistingKey_ReturnsNull started with key: {Key}", "nonexistent");
		// Act
		var result = await _cacheService.GetAsync<TestData>("nonexistent");

		// Assert
		result.Should().BeNull();
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.GetAsync{T}"/> returns null and removes the entry when the cache entry has expired.
	/// </summary>
	[Fact]
	public async Task GetAsync_WithExpiredEntry_ReturnsNullAndRemovesEntry()
	{
		_mockLogger.Object.LogInformation("GetAsync_WithExpiredEntry_ReturnsNullAndRemovesEntry started with key: {Key}", "expired:key");
		// Arrange
		var key = "expired:key";
		var value = new TestData { Id = 1, Name = "Test" };
		var ttl = TimeSpan.FromMilliseconds(100);
		await _cacheService.SetAsync(key, value, ttl);

		// Wait for expiration
		await Task.Delay(150);

		// Act
		var result = await _cacheService.GetAsync<TestData>(key);

		// Assert
		result.Should().BeNull();
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.SetAsync"/> stores the value in cache.
	/// </summary>
	[Fact]
	public async Task SetAsync_WithValue_StoresValue()
	{
		_mockLogger.Object.LogInformation("SetAsync_WithValue_StoresValue started with key: {Key}", "test:set");
		// Arrange
		var key = "test:set";
		var value = new TestData { Id = 2, Name = "SetTest" };

		// Act
		await _cacheService.SetAsync(key, value);
		var result = await _cacheService.GetAsync<TestData>(key);

		// Assert
		result.Should().NotBeNull();
		result?.Id.Should().Be(2);
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.RemoveAsync"/> removes the value from cache.
	/// </summary>
	[Fact]
	public async Task RemoveAsync_WithExistingKey_RemovesValue()
	{
		_mockLogger.Object.LogInformation("RemoveAsync_WithExistingKey_RemovesValue started with key: {Key}", "test:remove");
		// Arrange
		var key = "test:remove";
		var value = new TestData { Id = 1, Name = "ToRemove" };
		await _cacheService.SetAsync(key, value);

		// Act
		await _cacheService.RemoveAsync(key);
		var result = await _cacheService.GetAsync<TestData>(key);

		// Assert
		result.Should().BeNull();
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.RemoveByPatternAsync"/> removes all cache entries matching the specified pattern.
	/// </summary>
	[Fact]
	public async Task RemoveByPatternAsync_WithMatchingPattern_RemovesMatchingKeys()
	{
		_mockLogger.Object.LogInformation("RemoveByPatternAsync_WithMatchingPattern_RemovesMatchingKeys started with pattern: {Pattern}", "product:*");
		// Arrange
		await _cacheService.SetAsync("product:1", new TestData { Id = 1 });
		await _cacheService.SetAsync("product:2", new TestData { Id = 2 });
		await _cacheService.SetAsync("user:1", new TestData { Id = 3 });

		// Act
		await _cacheService.RemoveByPatternAsync("product:*");

		// Assert
		var product1 = await _cacheService.GetAsync<TestData>("product:1");
		var product2 = await _cacheService.GetAsync<TestData>("product:2");
		var user1 = await _cacheService.GetAsync<TestData>("user:1");

		product1.Should().BeNull();
		product2.Should().BeNull();
		user1.Should().NotBeNull();
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.ExistsAsync"/> returns true when the key exists.
	/// </summary>
	[Fact]
	public async Task ExistsAsync_WithExistingKey_ReturnsTrue()
	{
		_mockLogger.Object.LogInformation("ExistsAsync_WithExistingKey_ReturnsTrue started with key: {Key}", "exists:test");
		// Arrange
		var key = "exists:test";
		await _cacheService.SetAsync(key, new TestData { Id = 1 });

		// Act
		var exists = await _cacheService.ExistsAsync(key);

		// Assert
		exists.Should().BeTrue();
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.ExistsAsync"/> returns false when the key does not exist.
	/// </summary>
	[Fact]
	public async Task ExistsAsync_WithNonExistingKey_ReturnsFalse()
	{
		_mockLogger.Object.LogInformation("ExistsAsync_WithNonExistingKey_ReturnsFalse started with key: {Key}", "nonexistent:key");
		// Act
		var exists = await _cacheService.ExistsAsync("nonexistent:key");

		// Assert
		exists.Should().BeFalse();
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.ExistsAsync"/> returns false and removes the entry when the cache entry has expired.
	/// </summary>
	[Fact]
	public async Task ExistsAsync_WithExpiredKey_ReturnsFalseAndRemovesEntry()
	{
		_mockLogger.Object.LogInformation("ExistsAsync_WithExpiredKey_ReturnsFalseAndRemovesEntry started with key: {Key}", "expired:exists");
		// Arrange
		var key = "expired:exists";
		await _cacheService.SetAsync(key, new TestData { Id = 1 }, TimeSpan.FromMilliseconds(100));

		// Wait for expiration
		await Task.Delay(150);

		// Act
		var exists = await _cacheService.ExistsAsync(key);

		// Assert
		exists.Should().BeFalse();
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.GetOrSetAsync"/> returns the cached value without calling the factory function when the key exists.
	/// </summary>
	[Fact]
	public async Task GetOrSetAsync_WithCachedValue_ReturnsCachedValue()
	{
		_mockLogger.Object.LogInformation("GetOrSetAsync_WithCachedValue_ReturnsCachedValue started with key: {Key}", "getorset:cached");
		// Arrange
		var key = "getorset:cached";
		var cachedValue = new TestData { Id = 1, Name = "Cached" };
		await _cacheService.SetAsync(key, cachedValue);
		var factoryCalls = 0;

		// Act
		var result = await _cacheService.GetOrSetAsync(key, async () =>
		{
			factoryCalls++;
			return new TestData { Id = 2, Name = "New" };
		});

		// Assert
		result.Should().NotBeNull();
		result?.Name.Should().Be("Cached");
		factoryCalls.Should().Be(0);
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.GetOrSetAsync"/> calls the factory function and caches the result when the key does not exist.
	/// </summary>
	[Fact]
	public async Task GetOrSetAsync_WithMissingKey_CallsFactoryAndCachesValue()
	{
		_mockLogger.Object.LogInformation("GetOrSetAsync_WithMissingKey_CallsFactoryAndCachesValue started with key: {Key}", "getorset:missing");
		// Arrange
		var key = "getorset:missing";
		var newValue = new TestData { Id = 2, Name = "New" };
		var factoryCalls = 0;

		// Act
		var result = await _cacheService.GetOrSetAsync(key, async () =>
		{
			factoryCalls++;
			return newValue;
		});

		// Assert
		result.Should().NotBeNull();
		result?.Name.Should().Be("New");
		factoryCalls.Should().Be(1);

		var cachedResult = await _cacheService.GetAsync<TestData>(key);
		cachedResult.Should().NotBeNull();
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.IncrementAsync"/> initializes a new counter to 1 and increments it correctly.
	/// </summary>
	[Fact]
	public async Task IncrementAsync_WithNewKey_InitializesToOneAndIncrements()
	{
		_mockLogger.Object.LogInformation("IncrementAsync_WithNewKey_InitializesToOneAndIncrements started with key: {Key}", "counter:new");
		// Arrange
		var key = "counter:new";

		// Act
		var result1 = await _cacheService.IncrementAsync(key);
		var result2 = await _cacheService.IncrementAsync(key);
		var result3 = await _cacheService.IncrementAsync(key, 5);

		// Assert
		result1.Should().Be(1);
		result2.Should().Be(2);
		result3.Should().Be(7);
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.ExpireAsync"/> sets expiration on an existing cache entry.
	/// </summary>
	[Fact]
	public async Task ExpireAsync_WithExistingKey_SetsExpiration()
	{
		_mockLogger.Object.LogInformation("ExpireAsync_WithExistingKey_SetsExpiration started with key: {Key}", "expire:test");
		// Arrange
		var key = "expire:test";
		await _cacheService.SetAsync(key, new TestData { Id = 1 });

		// Act
		var result = await _cacheService.ExpireAsync(key, TimeSpan.FromMilliseconds(100));

		// Assert
		result.Should().BeTrue();
		await Task.Delay(150);

		var expired = await _cacheService.GetAsync<TestData>(key);
		expired.Should().BeNull();
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.ExpireAsync"/> returns false when the key does not exist.
	/// </summary>
	[Fact]
	public async Task ExpireAsync_WithNonExistingKey_ReturnsFalse()
	{
		_mockLogger.Object.LogInformation("ExpireAsync_WithNonExistingKey_ReturnsFalse started with key: {Key}", "nonexistent");
		// Act
		var result = await _cacheService.ExpireAsync("nonexistent", TimeSpan.FromSeconds(10));

		// Assert
		result.Should().BeFalse();
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.GetKeysAsync"/> returns all keys matching the specified pattern.
	/// </summary>
	[Fact]
	public async Task GetKeysAsync_WithPattern_ReturnsMatchingKeys()
	{
		_mockLogger.Object.LogInformation("GetKeysAsync_WithPattern_ReturnsMatchingKeys started with pattern: {Pattern}", "user:*");
		// Arrange
		await _cacheService.SetAsync("user:1", new TestData { Id = 1 });
		await _cacheService.SetAsync("user:2", new TestData { Id = 2 });
		await _cacheService.SetAsync("product:1", new TestData { Id = 3 });

		// Act
		var keys = await _cacheService.GetKeysAsync("user:*");

		// Assert
		keys.Should().Contain("user:1");
		keys.Should().Contain("user:2");
		keys.Should().NotContain("product:1");
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.FlushAllAsync"/> clears all cache entries.
	/// </summary>
	[Fact]
	public async Task FlushAllAsync_ClearsAllEntries()
	{
		_mockLogger.Object.LogInformation("FlushAllAsync_ClearsAllEntries started");
		// Arrange
		await _cacheService.SetAsync("key1", new TestData { Id = 1 });
		await _cacheService.SetAsync("key2", new TestData { Id = 2 });

		// Act
		await _cacheService.FlushAllAsync();

		// Assert
		var key1 = await _cacheService.GetAsync<TestData>("key1");
		var key2 = await _cacheService.GetAsync<TestData>("key2");

		key1.Should().BeNull();
		key2.Should().BeNull();
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.GetStatisticsAsync"/> returns correct cache statistics.
	/// </summary>
	[Fact]
	public async Task GetStatisticsAsync_ReturnsCorrectStats()
	{
		_mockLogger.Object.LogInformation("GetStatisticsAsync_ReturnsCorrectStats started");
		// Arrange
		await _cacheService.SetAsync("key1", new TestData { Id = 1 });
		await _cacheService.GetAsync<TestData>("key1"); // hit
		await _cacheService.GetAsync<TestData>("key2"); // miss

		// Act
		var stats = await _cacheService.GetStatisticsAsync();

		// Assert
		stats.TotalRequests.Should().BeGreaterThan(0);
		stats.CacheHits.Should().BeGreaterThan(0);
		stats.CacheMisses.Should().BeGreaterThan(0);
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.IncrementAsync"/> restarts an expired counter at the increment instead of continuing from its old value.
	/// </summary>
	[Fact]
	public async Task IncrementAsync_WithExpiredCounter_RestartsAtIncrement()
	{
		// Arrange
		var clock = new ManualTimeProvider();
		var cache = new MemoryCacheService(_mockLogger.Object, clock);
		var key = "counter:expired";
		await cache.IncrementAsync(key, 5);
		await cache.ExpireAsync(key, TimeSpan.FromSeconds(10));
		clock.Advance(TimeSpan.FromSeconds(11));

		// Act
		var result = await cache.IncrementAsync(key, 3);

		// Assert
		result.Should().Be(3);
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.IncrementAsync"/> replaces a non-numeric value with the increment (documented behaviour).
	/// </summary>
	[Fact]
	public async Task IncrementAsync_WithNonNumericValue_ReplacesValueWithIncrement()
	{
		// Arrange
		var key = "counter:non-numeric";
		await _cacheService.SetAsync(key, "not-a-number");

		// Act
		var result = await _cacheService.IncrementAsync(key, 2);

		// Assert
		result.Should().Be(2);
		(await _cacheService.GetAsync<string>(key)).Should().BeNull();
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.IncrementAsync"/> drops the TTL of a non-numeric value it replaces (documented behaviour).
	/// </summary>
	[Fact]
	public async Task IncrementAsync_WithNonNumericValueAndTtl_ReplacesValueWithoutTtl()
	{
		// Arrange
		var clock = new ManualTimeProvider();
		var cache = new MemoryCacheService(_mockLogger.Object, clock);
		var key = "counter:non-numeric-ttl";
		await cache.SetAsync(key, "not-a-number", TimeSpan.FromSeconds(10));
		await cache.IncrementAsync(key, 2);
		clock.Advance(TimeSpan.FromSeconds(11));

		// Act
		var result = await cache.IncrementAsync(key, 1);

		// Assert
		result.Should().Be(3);
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.ExpireAsync"/> returns false and does not revive an entry whose TTL has already elapsed.
	/// </summary>
	[Fact]
	public async Task ExpireAsync_WithExpiredKey_ReturnsFalseAndDoesNotRevive()
	{
		// Arrange
		var clock = new ManualTimeProvider();
		var cache = new MemoryCacheService(_mockLogger.Object, clock);
		var key = "expire:expired";
		await cache.SetAsync(key, new TestData { Id = 1 }, TimeSpan.FromSeconds(10));
		clock.Advance(TimeSpan.FromSeconds(11));

		// Act
		var result = await cache.ExpireAsync(key, TimeSpan.FromMinutes(1));

		// Assert
		result.Should().BeFalse();
		(await cache.GetAsync<TestData>(key)).Should().BeNull();
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.GetKeysAsync"/> does not list keys whose entries have already expired.
	/// </summary>
	[Fact]
	public async Task GetKeysAsync_WithExpiredKey_ExcludesExpiredKey()
	{
		// Arrange
		var clock = new ManualTimeProvider();
		var cache = new MemoryCacheService(_mockLogger.Object, clock);
		await cache.SetAsync("user:expired", new TestData { Id = 1 }, TimeSpan.FromSeconds(10));
		await cache.SetAsync("user:live", new TestData { Id = 2 });
		clock.Advance(TimeSpan.FromSeconds(11));

		// Act
		var keys = await cache.GetKeysAsync("user:*");

		// Assert
		keys.Should().Contain("user:live");
		keys.Should().NotContain("user:expired");
		(await cache.ExistsAsync("user:expired")).Should().BeFalse();
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.GetOrSetAsync"/> invokes the factory exactly once for parallel callers and returns the same instance to all of them.
	/// </summary>
	[Fact]
	public async Task GetOrSetAsync_WithParallelCallers_InvokesFactoryOnceAndSharesInstance()
	{
		// Arrange
		var key = "getorset:parallel";
		var factoryCalls = 0;

		// Act
		var results = await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => _cacheService.GetOrSetAsync(key, async () =>
		{
			Interlocked.Increment(ref factoryCalls);
			await Task.Delay(20);
			return new TestData { Id = 1, Name = "Parallel" };
		})));

		// Assert
		factoryCalls.Should().Be(1);
		results.Should().HaveCount(100);
		results.Distinct(ReferenceEqualityComparer.Instance).Should().HaveCount(1);
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.GetOrSetAsync"/> does not cache a failed factory call, so the next call runs the factory again.
	/// </summary>
	[Fact]
	public async Task GetOrSetAsync_WhenFactoryThrows_DoesNotPoisonKey()
	{
		// Arrange
		var key = "getorset:throws";
		var factoryCalls = 0;

		async Task<TestData> FailingFactory()
		{
			factoryCalls++;
			await Task.Yield();
			throw new InvalidOperationException("factory failed");
		}

		// Act
		var act = () => _cacheService.GetOrSetAsync<TestData>(key, FailingFactory);
		await act.Should().ThrowAsync<InvalidOperationException>();

		var recovered = await _cacheService.GetOrSetAsync(key, async () =>
		{
			factoryCalls++;
			await Task.Yield();
			return new TestData { Id = 2, Name = "Recovered" };
		}).WaitAsync(TimeSpan.FromSeconds(5));

		// Assert
		factoryCalls.Should().Be(2);
		recovered.Name.Should().Be("Recovered");
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.GetOrSetAsync"/> releases its per-key semaphore when the factory throws or succeeds, so none accumulate in the lock dictionary.
	/// </summary>
	[Fact]
	public async Task GetOrSetAsync_WhenFactoryThrows_DoesNotLeakSemaphores()
	{
		// Arrange: the lock dictionary is private, so it is read via reflection only for this leak check.
		var cache = new MemoryCacheService(_mockLogger.Object);

		// Act
		for (var i = 0; i < 50; i++)
		{
			var key = $"getorset:leak:{i}";
			var act = () => cache.GetOrSetAsync<TestData>(key, () => throw new InvalidOperationException("boom"));
			await act.Should().ThrowAsync<InvalidOperationException>();
		}

		for (var i = 0; i < 50; i++)
		{
			await cache.GetOrSetAsync($"getorset:ok:{i}", () => Task.FromResult(new TestData { Id = i }));
		}

		// Assert
		CountSemaphores(cache).Should().Be(0);
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.GetOrSetAsync"/> does not cache a null result, so the next call runs the factory again.
	/// </summary>
	[Fact]
	public async Task GetOrSetAsync_WhenFactoryReturnsNull_DoesNotCacheNull()
	{
		// Arrange
		var key = "getorset:null";
		var factoryCalls = 0;

		// Act
		var first = await _cacheService.GetOrSetAsync<TestData>(key, () =>
		{
			factoryCalls++;
			return Task.FromResult<TestData>(null!);
		});
		var existsAfterNull = await _cacheService.ExistsAsync(key);
		var second = await _cacheService.GetOrSetAsync(key, () =>
		{
			factoryCalls++;
			return Task.FromResult(new TestData { Id = 2 });
		});

		// Assert
		first.Should().BeNull();
		existsAfterNull.Should().BeFalse();
		second.Id.Should().Be(2);
		factoryCalls.Should().Be(2);
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.GetAsync{T}"/> counts a read of a key stored with a different type as a miss, not a hit.
	/// </summary>
	[Fact]
	public async Task GetAsync_WithDifferentStoredType_CountsAsMiss()
	{
		// Arrange
		await _cacheService.SetAsync("typed:key", new TestData { Id = 1 });

		// Act
		var result = await _cacheService.GetAsync<string>("typed:key");
		var stats = await _cacheService.GetStatisticsAsync();

		// Assert
		result.Should().BeNull();
		stats.CacheHits.Should().Be(0);
		stats.CacheMisses.Should().Be(1);
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.RemoveByPatternAsync"/> with the <c>featured_products:*</c> pattern removes only keys with that prefix.
	/// </summary>
	[Fact]
	public async Task RemoveByPatternAsync_WithFeaturedProductsPattern_RemovesOnlyMatchingKeys()
	{
		// Arrange
		await _cacheService.SetAsync("featured_products:1", new TestData { Id = 1 });
		await _cacheService.SetAsync("featured_products:2", new TestData { Id = 2 });
		await _cacheService.SetAsync("xfeatured_products:1", new TestData { Id = 3 });
		await _cacheService.SetAsync("featured_products", new TestData { Id = 4 });
		await _cacheService.SetAsync("product:1", new TestData { Id = 5 });

		// Act
		await _cacheService.RemoveByPatternAsync("featured_products:*");

		// Assert
		(await _cacheService.ExistsAsync("featured_products:1")).Should().BeFalse();
		(await _cacheService.ExistsAsync("featured_products:2")).Should().BeFalse();
		(await _cacheService.ExistsAsync("xfeatured_products:1")).Should().BeTrue();
		(await _cacheService.ExistsAsync("featured_products")).Should().BeTrue();
		(await _cacheService.ExistsAsync("product:1")).Should().BeTrue();
	}

	/// <summary>
	/// Tests that <see cref="MemoryCacheService.RemoveByPatternAsync"/> treats regex metacharacters in the pattern literally.
	/// </summary>
	[Fact]
	public async Task RemoveByPatternAsync_WithRegexMetacharacters_TreatsThemLiterally()
	{
		// Arrange
		await _cacheService.SetAsync("a.b:1", new TestData { Id = 1 });
		await _cacheService.SetAsync("axb:1", new TestData { Id = 2 });
		await _cacheService.SetAsync("a+b:1", new TestData { Id = 3 });
		await _cacheService.SetAsync("aab:1", new TestData { Id = 4 });

		// Act
		await _cacheService.RemoveByPatternAsync("a.b:*");

		// Assert
		(await _cacheService.ExistsAsync("a.b:1")).Should().BeFalse();
		(await _cacheService.ExistsAsync("axb:1")).Should().BeTrue();
		(await _cacheService.ExistsAsync("a+b:1")).Should().BeTrue();
		(await _cacheService.ExistsAsync("aab:1")).Should().BeTrue();
	}

	private static int CountSemaphores(MemoryCacheService cache)
	{
		var field = typeof(MemoryCacheService).GetField("_semaphores", BindingFlags.NonPublic | BindingFlags.Instance);
		field.Should().NotBeNull();
		return ((ICollection)field!.GetValue(cache)!).Count;
	}

	/// <summary>
	/// Manually advanced clock used to make expiry tests deterministic.
	/// </summary>
	private sealed class ManualTimeProvider : TimeProvider
	{
		private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

		/// <summary>
		/// Moves the clock forward by the given amount.
		/// </summary>
		public void Advance(TimeSpan by) => _now = _now.Add(by);

		public override DateTimeOffset GetUtcNow() => _now;
	}

	private class TestData
	{
		/// <summary>
		/// Gets or sets a test identifier.
		/// </summary>
		public int Id { get; set; }

		/// <summary>
		/// Gets or sets a test name.
		/// </summary>
		public string? Name { get; set; }
	}
}