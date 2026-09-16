namespace Inventar.Utils
{
    public sealed class ProductNumberNaturalComparer : IComparer<string>
    {
        public static ProductNumberNaturalComparer Instance { get; } = new();

        public int Compare(string? left, string? right)
        {
            var leftValue = left?.Trim() ?? string.Empty;
            var rightValue = right?.Trim() ?? string.Empty;
            var leftIndex = 0;
            var rightIndex = 0;

            while (leftIndex < leftValue.Length && rightIndex < rightValue.Length)
            {
                var leftIsDigit = char.IsDigit(leftValue[leftIndex]);
                var rightIsDigit = char.IsDigit(rightValue[rightIndex]);

                if (leftIsDigit && rightIsDigit)
                {
                    var leftDigitStart = leftIndex;
                    var rightDigitStart = rightIndex;

                    while (leftIndex < leftValue.Length && char.IsDigit(leftValue[leftIndex]))
                    {
                        leftIndex++;
                    }

                    while (rightIndex < rightValue.Length && char.IsDigit(rightValue[rightIndex]))
                    {
                        rightIndex++;
                    }

                    var leftSignificantStart = leftDigitStart;
                    while (leftSignificantStart < leftIndex && leftValue[leftSignificantStart] == '0')
                    {
                        leftSignificantStart++;
                    }

                    var rightSignificantStart = rightDigitStart;
                    while (rightSignificantStart < rightIndex && rightValue[rightSignificantStart] == '0')
                    {
                        rightSignificantStart++;
                    }

                    var leftSignificantLength = leftIndex - leftSignificantStart;
                    var rightSignificantLength = rightIndex - rightSignificantStart;
                    var numericLengthComparison = leftSignificantLength.CompareTo(rightSignificantLength);
                    if (numericLengthComparison != 0)
                    {
                        return numericLengthComparison;
                    }

                    for (var index = 0; index < leftSignificantLength; index++)
                    {
                        var digitComparison = leftValue[leftSignificantStart + index]
                            .CompareTo(rightValue[rightSignificantStart + index]);
                        if (digitComparison != 0)
                        {
                            return digitComparison;
                        }
                    }

                    var leadingZeroComparison = (leftSignificantStart - leftDigitStart)
                        .CompareTo(rightSignificantStart - rightDigitStart);
                    if (leadingZeroComparison != 0)
                    {
                        return leadingZeroComparison;
                    }

                    continue;
                }

                var characterComparison = char.ToUpperInvariant(leftValue[leftIndex])
                    .CompareTo(char.ToUpperInvariant(rightValue[rightIndex]));
                if (characterComparison != 0)
                {
                    return characterComparison;
                }

                leftIndex++;
                rightIndex++;
            }

            var lengthComparison = leftValue.Length.CompareTo(rightValue.Length);
            return lengthComparison != 0
                ? lengthComparison
                : string.Compare(leftValue, rightValue, StringComparison.CurrentCultureIgnoreCase);
        }
    }
}
