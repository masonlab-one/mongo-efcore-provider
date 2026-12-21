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
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using MongoDB.EntityFrameworkCore.Query.Expressions;

namespace MongoDB.EntityFrameworkCore.Query.NativeTranslation;

/// <summary>
/// <see cref="MongoExpressionTranslator"/> — <c>DateOnly.FromDateTime(date)</c> (EF-242). A <see cref="DateOnly"/>
/// is stored as a BSON date at midnight UTC, so the conversion is the date truncated to the day, the same
/// <c>$dateTrunc</c> that <c>DateTime.Date</c> renders.
/// </summary>
internal sealed partial class MongoExpressionTranslator
{
    private bool TryTranslateDateOnlyFromDateTime(Expression node, [NotNullWhen(true)] out MongoExpression? result)
    {
        result = null;

        if (node is not MethodCallExpression { Object: null, Method.Name: nameof(DateOnly.FromDateTime) } call
            || call.Method.DeclaringType != typeof(DateOnly)
            || call.Arguments.Count != 1)
        {
            return false;
        }

        // A literal such as `new DateTime(1996, 9, 16)` can arrive un-evaluated.
        var argument = call.Arguments[0];
        var date = TranslateOperand(argument);
        if (date is null && !TryEvaluateClosedSubtree(argument, out date))
            return false;

        if (date is null)
            return false;

        // The server truncates the stored UTC instant; a Local-kind property materializes as local time, whose
        // calendar day can differ (EF-459).
        if (NativeDateTimeKindReadBack.ReferencesKindSensitiveProperty(date))
            return false;

        result = new MongoDatePartExpression(date, MongoDatePart.Date);
        return true;
    }
}
