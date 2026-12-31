using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace GlyphRecognition
{
    public readonly struct TemplateMatch
    {
        public readonly GlyphGesture Template;
        // Weighted RMS distance
        public readonly float Distance;
        // Rotation (radians) that aligned the drawing to the template
        public readonly float Angle;

        public TemplateMatch(GlyphGesture template, float distance, float angle)
        {
            Template = template;
            Distance = distance;
            Angle = angle;
        }

        public override string ToString() => $"{Template.Name}: {Distance:F3} ({Angle * Mathf.Rad2Deg:F0}°)";
    }

    public readonly struct RecognitionResult
    {
        public readonly IReadOnlyList<TemplateMatch> Ranking;

        public readonly Vector2 Centroid;
        public readonly float Scale;

        /// Best matching template, or null if no template has this many strokes
        public GlyphGesture RecognizedGesture => Ranking.Count > 0 ? Ranking[0].Template : null;
    
        /// Distance of the best match
        public float Distance => Ranking.Count > 0 ? Ranking[0].Distance : float.MaxValue;
    
        /// Rotation of the best match
        public float Angle => Ranking.Count > 0 ? Ranking[0].Angle : 0f;
    
        /// Distance from second-best template
        public float Intent => Ranking.Count > 1 ? Ranking[1].Distance - Ranking[0].Distance : float.PositiveInfinity;

        public RecognitionResult(IReadOnlyList<TemplateMatch> ranking, Vector2 centroid, float scale)
        {
            Ranking = ranking;
            Centroid = centroid;
            Scale = scale;
        }
    }

    public class GlyphRecognizer
    {
        // Wobble tolerance for spells that aren't oriented. Oriented spells accept any angle.
        private const float MAX_ROTATION_DEGREES = 20f;

        private readonly List<GlyphGesture> _templates;

        public GlyphRecognizer(IEnumerable<GlyphGesture> gestures)
        {
            _templates = gestures.ToList();
        }
    
        public RecognitionResult Recognize(Vector2[][] drawnRawStrokes)
        {
            var drawn = new GlyphGesture("", drawnRawStrokes);
            var ranking = new List<TemplateMatch>();

            foreach (var template in _templates)
            {
                // Only check spells with same strokes count
                if (template.StrokesCount != drawn.StrokesCount) continue;

                float limit = template.Oriented ? Mathf.PI : MAX_ROTATION_DEGREES * Mathf.Deg2Rad;
                float d = BestMatch(drawn, template, limit, out float angle);
                ranking.Add(new TemplateMatch(template, d, angle));
            }

            ranking.Sort((x, y) => x.Distance.CompareTo(y.Distance));
            return new RecognitionResult(ranking, drawn.Centroid, drawn.Scale);
        }
        
        // Every option of a stroke pair is a point (dot, cross), and a combination scores by the sum of its points.
        // The score is convex in that sum, so the best one is a corner of the hull of all sums: the Minkowski sum
        // of each pair's hull. Cost = strokes! × corners
        private float BestMatch(GlyphGesture drawn, GlyphGesture template, float maxRotation, out float bestAngle)
        {
            int count = drawn.StrokesCount;
            
            var hulls = new Vector2[count * count][];
            var norms = new float[count * count];
            for (int j = 0; j < count; j++)
            {
                for (int t = 0; t < count; t++)
                {
                    float w = 0.5f * (drawn.StrokeWeights[j] + template.StrokeWeights[t]);
                    hulls[j * count + t] = PairHull(
                        drawn.Strokes[j], template.Strokes[t], w, template.Closed[t], out norms[j * count + t]);
                }
            }
            
            float cosMax = Mathf.Cos(maxRotation);
            float sinMax = Mathf.Sin(maxRotation);
            float bestD2 = float.MaxValue;
            Vector2 bestSum = Vector2.zero;
            
            // j = drawn stroke to pair next, usedMask = template strokes already paired,
            // sums = hull of the (dot, cross) sums so far, z = norms so far (the same for every option of a pair)
            void Search(int j, int usedMask, Vector2[] sums, float z)
            {
                if (j == count)
                {
                    foreach (Vector2 v in sums)
                    {
                        // Best rotation in closed form, clamped to the tolerance
                        float magnitude = v.magnitude;
                        float aligned = v.x >= magnitude * cosMax ? magnitude : v.x * cosMax + Mathf.Abs(v.y) * sinMax;
                        float d2 = z - 2f * aligned;
                        
                        if (d2 < bestD2)
                        {
                            bestD2 = d2;
                            bestSum = v;
                        }
                    }
                    return;
                }
                
                for (int t = 0; t < count; t++)
                {
                    if ((usedMask & (1 << t)) != 0)
                        continue;
                    
                    Search(j + 1, usedMask | (1 << t), Minkowski(sums, hulls[j * count + t]), z + norms[j * count + t]);
                }
            }
            
            Search(0, 0, new[] { Vector2.zero }, 0f);
            
            bestAngle = Mathf.Clamp(Mathf.Atan2(bestSum.y, bestSum.x), -maxRotation, maxRotation);
            return Mathf.Sqrt(Mathf.Max(bestD2, 0f));
        }
        
        // Hull of the (dot, cross) of a drawn stroke against a template stroke, in both directions and, for closed
        // template strokes, from every start point. norms is the same for all of them
        private Vector2[] PairHull(Vector2[] sDrawn, Vector2[] sTemplate, float w, bool closed, out float norms)
        {
            int n = sDrawn.Length;
            int m = closed ? n - 1 : n; // A closed stroke's last point repeats its first: use the distinct ones only
            int shifts = closed ? m : 1;
            w /= m;
            
            norms = 0f;
            for (int i = 0; i < m; i++)
                norms += sDrawn[i].sqrMagnitude + sTemplate[i].sqrMagnitude;
            norms *= w;
            
            var options = new List<Vector2>(2 * shifts);
            for (int shift = 0; shift < shifts; shift++)
            {
                for (int reversed = 0; reversed < 2; reversed++)
                {
                    float dot = 0f, cross = 0f;
                    
                    for (int i = 0; i < m; i++)
                    {
                        int k = closed
                            ? (reversed == 1 ? shift - i + m : shift + i) % m
                            : (reversed == 1 ? n - 1 - i : i);
                        Vector2 p = sDrawn[k];
                        Vector2 q = sTemplate[i];
                        
                        dot += p.x * q.x + p.y * q.y;
                        cross += p.x * q.y - p.y * q.x;
                    }
                    
                    options.Add(new Vector2(w * dot, w * cross));
                }
            }
            
            return Hull(options);
        }
        
        // Convex hull (Andrew's monotone chain), counterclockwise from the lowest-left point
        private Vector2[] Hull(List<Vector2> points)
        {
            points.Sort((p, q) => p.x != q.x ? p.x.CompareTo(q.x) : p.y.CompareTo(q.y));
            if (points.Count < 3)
                return points.ToArray();
            
            var hull = new Vector2[2 * points.Count];
            int k = 0;
            for (int i = 0; i < points.Count; i++)
            {
                while (k >= 2 && Cross(hull[k - 2], hull[k - 1], points[i]) <= 0f) k--;
                hull[k++] = points[i];
            }
            for (int i = points.Count - 2, lower = k + 1; i >= 0; i--)
            {
                while (k >= lower && Cross(hull[k - 2], hull[k - 1], points[i]) <= 0f) k--;
                hull[k++] = points[i];
            }
            
            System.Array.Resize(ref hull, k - 1); // The last point repeats the first
            return hull;
        }
        
        // Minkowski sum of two convex polygons: hull of every pairwise vertex sum. Slower than merging the edges by
        // angle, but that merge breaks on near-vertical edges, where rounding can flip an edge's direction
        private Vector2[] Minkowski(Vector2[] a, Vector2[] b)
        {
            var sums = new List<Vector2>(a.Length * b.Length);
            foreach (Vector2 p in a)
                foreach (Vector2 q in b)
                    sums.Add(p + q);
            
            return Hull(sums);
        }
        
        private static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);
    }
}