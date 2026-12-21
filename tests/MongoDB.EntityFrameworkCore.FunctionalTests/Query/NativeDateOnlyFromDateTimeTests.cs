/* Copyright 2023-present MongoDB Inc.
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 * http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// <c>DateOnly.FromDateTime(date)</c> renders <c>$dateTrunc</c> to the day (EF-242). The driver's LINQ provider
/// doesn't translate it, so only the native modes are compared with the in-memory result.
/// </summary>
public class NativeDateOnlyFromDateTimeTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Row
    {
        public int Id { get; set; }
        public DateTime When { get; set; }
        public DateTime? Due { get; set; }
        public DateOnly Day { get; set; }
    }

    private static readonly DateTime Base = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly Row[] Rows =
    [
        new() { Id = 1, When = Base.AddHours(9), Due = Base.AddDays(3).AddHours(23), Day = new DateOnly(2020, 1, 1) },
        new() { Id = 2, When = Base.AddDays(1).AddMinutes(1), Due = null, Day = new DateOnly(2020, 1, 1) },
        new() { Id = 3, When = Base.AddDays(1).AddHours(23).AddMinutes(59), Due = Base.AddDays(10), Day = new DateOnly(2020, 1, 2) }
    ];

    [Theory]
    [InlineData("equals_constant")]
    [InlineData("equals_parameter")]
    [InlineData("greater_than_parameter")]
    [InlineData("lifted_nullable")]
    [InlineData("equals_dateonly_property")]
    public void FromDateTime_filters_natively(string shape)
    {
        var collection = Seed(nameof(FromDateTime_filters_natively) + shape);
        var day = new DateOnly(2020, 1, 2);
        Func<Row, bool> expected = shape switch
        {
            "equals_constant" => r => DateOnly.FromDateTime(r.When) == new DateOnly(2020, 1, 2),
            "equals_parameter" => r => DateOnly.FromDateTime(r.When) == day,
            "greater_than_parameter" => r => DateOnly.FromDateTime(r.When) > new DateOnly(2020, 1, 1),
            "lifted_nullable" => r => r.Due.HasValue && DateOnly.FromDateTime(r.Due.Value) == new DateOnly(2020, 1, 4),
            _ => r => DateOnly.FromDateTime(r.When) == r.Day
        };

        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native })
        {
            using var db = Create(collection, mode);
            var q = db.Entities.AsNoTracking();
            q = shape switch
            {
                "equals_constant" => q.Where(r => DateOnly.FromDateTime(r.When) == new DateOnly(2020, 1, 2)),
                "equals_parameter" => q.Where(r => DateOnly.FromDateTime(r.When) == day),
                "greater_than_parameter" => q.Where(r => DateOnly.FromDateTime(r.When) > new DateOnly(2020, 1, 1)),
                "lifted_nullable" => q.Where(r => r.Due.HasValue && DateOnly.FromDateTime(r.Due.Value) == new DateOnly(2020, 1, 4)),
                _ => q.Where(r => DateOnly.FromDateTime(r.When) == r.Day)
            };

            var ids = q.OrderBy(r => r.Id).Select(r => r.Id).ToList();
            Assert.Equal(Rows.Where(expected).Select(r => r.Id).ToList(), ids);
            Assert.NotEmpty(ids);
        }
    }

    [Fact]
    public void FromDateTime_projects_as_DateOnly()
    {
        var collection = Seed(nameof(FromDateTime_projects_as_DateOnly));
        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native })
        {
            using var db = Create(collection, mode);
            var days = db.Entities.AsNoTracking()
                .OrderBy(r => r.Id)
                .Select(r => DateOnly.FromDateTime(r.When))
                .ToList();

            Assert.Equal(Rows.Select(r => DateOnly.FromDateTime(r.When)).ToList(), days);
        }
    }

    [Fact]
    public void Projected_DateOnly_literal_still_materializes()
    {
        var collection = Seed(nameof(Projected_DateOnly_literal_still_materializes));
        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native })
        {
            using var db = Create(collection, mode);
            var rows = db.Entities.AsNoTracking()
                .OrderBy(r => r.Id)
                .Select(r => new { r.Id, Literal = new DateOnly(2021, 5, 6), Same = DateOnly.FromDateTime(r.When) == new DateOnly(2020, 1, 2) })
                .ToList();

            Assert.All(rows, r => Assert.Equal(new DateOnly(2021, 5, 6), r.Literal));
            Assert.Equal(Rows.Select(r => DateOnly.FromDateTime(r.When) == new DateOnly(2020, 1, 2)).ToList(), rows.Select(r => r.Same).ToList());
        }
    }

    [Fact]
    public void Driver_linq_does_not_translate_it()
    {
        var collection = Seed(nameof(Driver_linq_does_not_translate_it));
        using var db = Create(collection, MongoQueryProvider.DriverLinq);
        Assert.ThrowsAny<Exception>(
            () => db.Entities.Where(r => DateOnly.FromDateTime(r.When) == new DateOnly(2020, 1, 2)).Select(r => r.Id).ToList());
    }

    [Fact]
    public void Local_kind_property_declines()
    {
        // The server truncates the UTC instant; a Local-kind value's calendar day can differ.
        var collection = Seed(nameof(Local_kind_property_declines));
        using var db = Create(collection, MongoQueryProvider.NativeOnly, b => b.Entity<Row>().Property(r => r.When).HasDateTimeKind(DateTimeKind.Local));
        Assert.Throws<NativeTranslationNotSupportedException>(
            () => db.Entities.Where(r => DateOnly.FromDateTime(r.When) == new DateOnly(2020, 1, 2)).Select(r => r.Id).ToList());
    }

    private static SingleEntityDbContext<Row> Create(
        IMongoCollection<Row> collection, MongoQueryProvider mode, Action<ModelBuilder>? modelBuilderAction = null)
        => SingleEntityDbContext.Create(
            collection,
            modelBuilderAction,
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
            });

    private IMongoCollection<Row> Seed(string testName)
    {
        var name = TemporaryDatabaseFixtureBase.CreateCollectionName(testName) + Guid.NewGuid().ToString("N")[..8];
        var collection = database.MongoDatabase.GetCollection<Row>(name);
        using (var db = Create(collection, MongoQueryProvider.NativeOnly))
        {
            db.Entities.AddRange(Rows.Select(r => new Row { Id = r.Id, When = r.When, Due = r.Due, Day = r.Day }));
            db.SaveChanges();
        }

        return collection;
    }
}
