using System.Collections.Generic;

namespace DVRAT
{
    /// <summary>Orders strings with digit runs compared by value, so E1O comes before E10O.</summary>
    public sealed class NaturalOrder : IComparer<string>
    {
        public static readonly NaturalOrder Instance = new NaturalOrder();

        public int Compare(string a, string b)
        {
            if (ReferenceEquals(a, b)) return 0;
            if (a == null) return -1;
            if (b == null) return 1;
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
                {
                    int startA = i, startB = j;
                    while (startA < a.Length - 1 && a[startA] == '0' && char.IsDigit(a[startA + 1])) startA++;
                    while (startB < b.Length - 1 && b[startB] == '0' && char.IsDigit(b[startB + 1])) startB++;
                    int endA = startA, endB = startB;
                    while (endA < a.Length && char.IsDigit(a[endA])) endA++;
                    while (endB < b.Length && char.IsDigit(b[endB])) endB++;
                    int lengthA = endA - startA, lengthB = endB - startB;
                    if (lengthA != lengthB) return lengthA - lengthB;
                    int digits = string.CompareOrdinal(a, startA, b, startB, lengthA);
                    if (digits != 0) return digits;
                    i = endA;
                    j = endB;
                    continue;
                }
                if (a[i] != b[j]) return a[i] - b[j];
                i++;
                j++;
            }
            int rest = (a.Length - i) - (b.Length - j);
            return rest != 0 ? rest : string.CompareOrdinal(a, b);
        }
    }
}
