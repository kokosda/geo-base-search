using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using GeoBaseSearch.Infrastructure.DataAccess;
using NUnit.Framework;

namespace GeoBaseSearch.Infrastructure.Tests.DataAccess;

[TestFixture]
public sealed class GeoBaseImageTests
{
	// The test resource is the same geobase.dat the application ships with: 100000 records, 11.2 MB.
	private static GeoBaseImage LoadImage()
	{
		return new GeoBaseImage(File.ReadAllBytes("Resources/geobase.dat"));
	}

	private static uint ToUInt32IpAddress(string ipAddress)
	{
		var parts = ipAddress.Split('.').Select(byte.Parse).ToArray();

		// Same little-endian mapping as IpAddressConverter uses: first octet is the least significant byte.
		return (uint)(parts[0] | (parts[1] << 8) | (parts[2] << 16) | (parts[3] << 24));
	}

	[TestCase(TestName = "When correct geobase image is created, then header is parsed exactly.")]
	public void Constructor_WhenCorrectImage_CreatesParsedHeader()
	{
		// Act
		var image = LoadImage();

		// Assert
		Assert.AreEqual(1, image.Header.Version);
		Assert.AreEqual("Geo.IP", image.Header.Name);
		Assert.AreEqual(1487167858UL, image.Header.Timestamp);
		Assert.AreEqual(100000, image.Header.Records);
		Assert.AreEqual(60U, image.Header.OffsetRanges);
		Assert.AreEqual(10800060U, image.Header.OffsetCities);
		Assert.AreEqual(1200060U, image.Header.OffsetLocations);
	}

	[TestCase(TestName = "When geobase image is created from the file, then loading fits the 30 ms budget.")]
	public void Constructor_WhenCreatedFromFile_LoadsWithinBudget()
	{
		// Act
		var sw = Stopwatch.StartNew();
		var image = LoadImage();
		sw.Stop();

		// Assert: the requirement is "no more than 30 ms" for reading the database from SSD;
		// only the file read and the 60 byte header parse happen during this time.
		Console.WriteLine($"Geobase image loaded in {sw.Elapsed.TotalMilliseconds:F1}ms.");
		Assert.That(sw.Elapsed.TotalMilliseconds, Is.LessThan(30), "Startup load exceeded the 30 ms budget.");
		Assert.IsNotNull(image);
	}

	[TestCase(TestName = "When image is corrupted, then creation fails fast with FormatException.")]
	public void Constructor_WhenImageIsCorrupted_ThrowsFormatException()
	{
		// Arrange: header claims more records than the image can contain.
		var image = new byte[64];
		Buffer.BlockCopy(BitConverter.GetBytes(1), 0, image, 0, 4);
		Buffer.BlockCopy(BitConverter.GetBytes(100000), 0, image, 44, 4);
		Buffer.BlockCopy(BitConverter.GetBytes(60U), 0, image, 48, 4);
		Buffer.BlockCopy(BitConverter.GetBytes(60U), 0, image, 52, 4);
		Buffer.BlockCopy(BitConverter.GetBytes(60U), 0, image, 56, 4);

		// Act / Assert
		Assert.That(() => new GeoBaseImage(image), Throws.InstanceOf<FormatException>());
	}

	[TestCase(8U, TestName = "When IP address is the first record, then location is found. 8")]
	public void FindLocationByIpAddress_WhenAddressIsFirstRecord_ReturnsLocation(uint ipAddress)
	{
		// Arrange
		var image = LoadImage();

		// Act
		var location = image.FindLocationByIpAddress(ipAddress);

		// Assert: values verified against the shipped geobase.dat first interval [8, 55472].
		Assert.IsNotNull(location);
		Assert.AreEqual("cou_UJO", location!.Country);
		Assert.AreEqual("reg_U", location.Region);
		Assert.AreEqual("pos_582423", location.Postal);
		Assert.AreEqual("cit_Elu", location.City);
		Assert.AreEqual("org_Eba Abacir L", location.Organization);
		Assert.That(location.Longitude, Is.EqualTo(-51.5246f).Within(0.0001f));
		Assert.That(location.Latitude, Is.EqualTo(-96.2552f).Within(0.0001f));
	}

	[TestCase("139.245.25.155", TestName = "When IP address is a middle record, then location is found.")]
	public void FindLocationByIpAddress_WhenAddressIsMiddleRecord_ReturnsLocation(string ipAddressString)
	{
		// Arrange
		var image = LoadImage();

		// Act
		var location = image.FindLocationByIpAddress(ToUInt32IpAddress(ipAddressString));

		// Assert
		Assert.IsNotNull(location);
		Assert.AreEqual("cou_ED", location!.Country);
		Assert.AreEqual("reg_On ", location.Region);
		Assert.AreEqual("pos_16450", location.Postal);
		Assert.AreEqual("cit_Igexaboji", location.City);
	}

	[TestCase(3U, TestName = "When IP address is below the first interval, then null is returned.")]
	[TestCase(0U, TestName = "When IP address is zero and the image starts above zero, then null is returned.")]
	public void FindLocationByIpAddress_WhenAddressIsOutsideAllIntervals_ReturnsNull(uint ipAddress)
	{
		// Arrange
		var image = LoadImage();

		// Act
		var location = image.FindLocationByIpAddress(ipAddress);

		// Assert
		Assert.IsNull(location);
	}

	[TestCase("cit_Elu", 29, TestName = "When city exists in the image, then all exact-match locations are returned.")]
	[TestCase("cit_A ", 159, TestName = "When city contains a trailing space, then it is matched exactly.")]
	public void FindLocationsByCity_WhenCityExists_ReturnsAllExactMatches(string city, int expectedCount)
	{
		// Arrange
		var image = LoadImage();

		// Act
		var locations = image.FindLocationsByCity(city);

		// Assert
		Assert.AreEqual(expectedCount, locations.Length);
		foreach (var location in locations)
		{
			Assert.IsNotNull(location);
			Assert.AreEqual(city, location!.City);
			Assert.AreEqual(city.Length, location.City.Length, "City must be materialized without padding or NUL characters.");
		}
	}

	[TestCase("cit_elu", TestName = "When city differs in case, then nothing is returned (case sensitive).")]
	[TestCase("CIT_ELU", TestName = "When city differs in case (upper), then nothing is returned (case sensitive).")]
	[TestCase("cit_A", TestName = "When city is a strict prefix of an existing city (cit_A vs cit_A space), then nothing is returned (exact match).")]
	[TestCase("cit_Elux", TestName = "When city extends an existing city, then nothing is returned (exact match).")]
	[TestCase("cit_Nope1", TestName = "When city does not exist, then nothing is returned.")]
	public void FindLocationsByCity_WhenCityDoesNotMatchExactly_ReturnsEmpty(string city)
	{
		// Arrange
		var image = LoadImage();

		// Act
		var locations = image.FindLocationsByCity(city);

		// Assert
		Assert.IsEmpty(locations);
	}

	[TestCase(TestName = "When image is loaded, then the city index is sorted in ordinal order.")]
	public void CityIndex_IsSortedOrdinally()
	{
		// Arrange
		var image = LoadImage();
		var previous = image.GetIndexedCity(0);

		// Act / Assert: the binary search correctness depends on this ordering.
		for (var position = 1; position < image.Header.Records; position++)
		{
			var current = image.GetIndexedCity(position);
			Assert.That(string.CompareOrdinal(current, previous), Is.GreaterThanOrEqualTo(0), $"City index is not ordinal-sorted at position {position}.");
			previous = current;
		}
	}
}
