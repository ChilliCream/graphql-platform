using NetTopologySuite.Geometries;

namespace HotChocolate.Types.Spatial.Transformation;

/// <summary>
/// Transforms a geometry into another coordinates system
/// </summary>
public interface IGeometryTransformer
{
    /// <summary>
    /// <para>
    /// Transform the geometry into a coordinate system
    /// </para>
    /// <para>
    /// This method transforms the coordinate in place. The instance of the coordinate
    /// will stay the same.
    /// </para>
    /// </summary>
    /// <param name="geometry">The geometry that should be transformed</param>
    /// <param name="targetSrid">The coordinate system it should be transformed to</param>
    void TransformInPlace(Geometry geometry, int targetSrid);
}
