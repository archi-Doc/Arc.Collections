// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Linq;
using Xunit;

namespace XunitTest;

public class RandomDataTest
{
    [Theory]
    [InlineData(int.MinValue, int.MinValue + 2)]
    [InlineData(int.MaxValue - 2, int.MaxValue)]
    public void UniqueSampleIncludesBothEndpoints(int first, int last)
    {
        var sample = TestHelper.GetUniqueRandomNumbers(new Random(1286), first, last, 3);
        Assert.Equal(new[] { first, first + 1, last }, sample.Order());
    }
}
