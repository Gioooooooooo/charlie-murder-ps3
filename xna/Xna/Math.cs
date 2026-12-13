// Microsoft.Xna.Framework value types (Vector2/3/4, Matrix, Point, Rectangle, Color,
// MathHelper, PlayerIndex). Arithmetic follows XNA 4.0 operation for operation (for example
// vector / scalar multiplies by the reciprocal, as XNA does), so results match the 360 build
// bit for bit wherever single-precision IEEE arithmetic is used.
using System;

namespace Microsoft.Xna.Framework
{
    public enum PlayerIndex { One = 0, Two = 1, Three = 2, Four = 3 }

    public static class MathHelper
    {
        public const float E = 2.7182817f;
        public const float Log10E = 0.4342945f;
        public const float Log2E = 1.442695f;
        public const float Pi = 3.1415927f;
        public const float PiOver2 = 1.5707964f;
        public const float PiOver4 = 0.7853982f;
        public const float TwoPi = 6.2831855f;

        public static float ToRadians(float degrees) { return degrees * 0.017453292f; }
        public static float ToDegrees(float radians) { return radians * 57.29578f; }
        public static float Distance(float value1, float value2) { return Math.Abs(value1 - value2); }
        public static float Min(float value1, float value2) { return Math.Min(value1, value2); }
        public static float Max(float value1, float value2) { return Math.Max(value1, value2); }
        public static float Clamp(float value, float min, float max)
        {
            value = (value > max) ? max : value;
            value = (value < min) ? min : value;
            return value;
        }
        public static float Lerp(float value1, float value2, float amount) { return value1 + (value2 - value1) * amount; }
        public static float SmoothStep(float value1, float value2, float amount)
        {
            float num = Clamp(amount, 0f, 1f);
            return Lerp(value1, value2, num * num * (3f - 2f * num));
        }
        public static float WrapAngle(float angle)
        {
            angle = (float)Math.IEEERemainderNotUsed(angle, 6.2831854820251465);
            if (angle <= -3.141593f) angle += 6.283185f;
            else if (angle > 3.141593f) angle -= 6.283185f;
            return angle;
        }
    }

    public struct Point : IEquatable<Point>
    {
        public int X;
        public int Y;
        public Point(int x, int y) { X = x; Y = y; }
        public static Point Zero { get { return new Point(0, 0); } }
        public bool Equals(Point other) { return X == other.X && Y == other.Y; }
        public override bool Equals(object obj) { return obj is Point && Equals((Point)obj); }
        public override int GetHashCode() { return X ^ Y; }
        public static bool operator ==(Point a, Point b) { return a.X == b.X && a.Y == b.Y; }
        public static bool operator !=(Point a, Point b) { return a.X != b.X || a.Y != b.Y; }
        public override string ToString() { return "{X:" + X.ToString() + " Y:" + Y.ToString() + "}"; }
    }

    public struct Rectangle : IEquatable<Rectangle>
    {
        public int X;
        public int Y;
        public int Width;
        public int Height;

        public Rectangle(int x, int y, int width, int height) { X = x; Y = y; Width = width; Height = height; }
        public static Rectangle Empty { get { return new Rectangle(); } }
        public int Left { get { return X; } }
        public int Right { get { return X + Width; } }
        public int Top { get { return Y; } }
        public int Bottom { get { return Y + Height; } }
        public Point Location { get { return new Point(X, Y); } set { X = value.X; Y = value.Y; } }
        public Point Center { get { return new Point(X + Width / 2, Y + Height / 2); } }
        public bool IsEmpty { get { return Width == 0 && Height == 0 && X == 0 && Y == 0; } }
        public bool Contains(int x, int y) { return X <= x && x < X + Width && Y <= y && y < Y + Height; }
        public bool Contains(Point value) { return Contains(value.X, value.Y); }
        public bool Contains(Rectangle value)
        {
            return X <= value.X && value.X + value.Width <= X + Width && Y <= value.Y && value.Y + value.Height <= Y + Height;
        }
        public bool Intersects(Rectangle value)
        {
            return value.X < X + Width && X < value.X + value.Width && value.Y < Y + Height && Y < value.Y + value.Height;
        }
        public void Offset(int offsetX, int offsetY) { X += offsetX; Y += offsetY; }
        public void Inflate(int horizontalAmount, int verticalAmount)
        {
            X -= horizontalAmount; Y -= verticalAmount; Width += horizontalAmount * 2; Height += verticalAmount * 2;
        }
        public bool Equals(Rectangle other) { return X == other.X && Y == other.Y && Width == other.Width && Height == other.Height; }
        public override bool Equals(object obj) { return obj is Rectangle && Equals((Rectangle)obj); }
        public override int GetHashCode() { return X ^ Y ^ Width ^ Height; }
        public static bool operator ==(Rectangle a, Rectangle b) { return a.Equals(b); }
        public static bool operator !=(Rectangle a, Rectangle b) { return !a.Equals(b); }
        public override string ToString()
        {
            return "{X:" + X.ToString() + " Y:" + Y.ToString() + " Width:" + Width.ToString() + " Height:" + Height.ToString() + "}";
        }
    }

    public struct Vector2 : IEquatable<Vector2>
    {
        public float X;
        public float Y;

        public Vector2(float x, float y) { X = x; Y = y; }
        public Vector2(float value) { X = value; Y = value; }

        public static Vector2 Zero { get { return new Vector2(0f, 0f); } }
        public static Vector2 One { get { return new Vector2(1f, 1f); } }
        public static Vector2 UnitX { get { return new Vector2(1f, 0f); } }
        public static Vector2 UnitY { get { return new Vector2(0f, 1f); } }

        public float Length() { float num = X * X + Y * Y; return (float)Math.Sqrt(num); }
        public float LengthSquared() { return X * X + Y * Y; }
        public void Normalize()
        {
            float num = X * X + Y * Y;
            float num2 = 1f / (float)Math.Sqrt(num);
            X *= num2; Y *= num2;
        }
        public static Vector2 Normalize(Vector2 value)
        {
            float num = value.X * value.X + value.Y * value.Y;
            float num2 = 1f / (float)Math.Sqrt(num);
            Vector2 r; r.X = value.X * num2; r.Y = value.Y * num2; return r;
        }
        public static float Distance(Vector2 value1, Vector2 value2)
        {
            float num = value1.X - value2.X; float num2 = value1.Y - value2.Y;
            float num3 = num * num + num2 * num2;
            return (float)Math.Sqrt(num3);
        }
        public static float DistanceSquared(Vector2 value1, Vector2 value2)
        {
            float num = value1.X - value2.X; float num2 = value1.Y - value2.Y;
            return num * num + num2 * num2;
        }
        public static float Dot(Vector2 value1, Vector2 value2) { return value1.X * value2.X + value1.Y * value2.Y; }
        public static Vector2 Lerp(Vector2 value1, Vector2 value2, float amount)
        {
            Vector2 r; r.X = value1.X + (value2.X - value1.X) * amount; r.Y = value1.Y + (value2.Y - value1.Y) * amount; return r;
        }
        public static Vector2 Transform(Vector2 position, Matrix matrix)
        {
            float num = position.X * matrix.M11 + position.Y * matrix.M21 + matrix.M41;
            float num2 = position.X * matrix.M12 + position.Y * matrix.M22 + matrix.M42;
            Vector2 r; r.X = num; r.Y = num2; return r;
        }
        public static Vector2 operator -(Vector2 value) { Vector2 r; r.X = -value.X; r.Y = -value.Y; return r; }
        public static Vector2 operator +(Vector2 value1, Vector2 value2) { Vector2 r; r.X = value1.X + value2.X; r.Y = value1.Y + value2.Y; return r; }
        public static Vector2 operator -(Vector2 value1, Vector2 value2) { Vector2 r; r.X = value1.X - value2.X; r.Y = value1.Y - value2.Y; return r; }
        public static Vector2 operator *(Vector2 value1, Vector2 value2) { Vector2 r; r.X = value1.X * value2.X; r.Y = value1.Y * value2.Y; return r; }
        public static Vector2 operator *(Vector2 value, float scaleFactor) { Vector2 r; r.X = value.X * scaleFactor; r.Y = value.Y * scaleFactor; return r; }
        public static Vector2 operator *(float scaleFactor, Vector2 value) { Vector2 r; r.X = value.X * scaleFactor; r.Y = value.Y * scaleFactor; return r; }
        public static Vector2 operator /(Vector2 value1, Vector2 value2) { Vector2 r; r.X = value1.X / value2.X; r.Y = value1.Y / value2.Y; return r; }
        public static Vector2 operator /(Vector2 value1, float divider)
        {
            float num = 1f / divider;
            Vector2 r; r.X = value1.X * num; r.Y = value1.Y * num; return r;
        }
        public static bool operator ==(Vector2 value1, Vector2 value2) { return value1.X == value2.X && value1.Y == value2.Y; }
        public static bool operator !=(Vector2 value1, Vector2 value2) { return value1.X != value2.X || value1.Y != value2.Y; }
        public bool Equals(Vector2 other) { return X == other.X && Y == other.Y; }
        public override bool Equals(object obj) { return obj is Vector2 && Equals((Vector2)obj); }
        public override int GetHashCode() { return X.GetHashCode() + Y.GetHashCode(); }
        public override string ToString() { return "{X:" + X.ToString() + " Y:" + Y.ToString() + "}"; }
    }

    public struct Vector3 : IEquatable<Vector3>
    {
        public float X;
        public float Y;
        public float Z;

        public Vector3(float x, float y, float z) { X = x; Y = y; Z = z; }
        public Vector3(float value) { X = value; Y = value; Z = value; }
        public Vector3(Vector2 value, float z) { X = value.X; Y = value.Y; Z = z; }

        public static Vector3 Zero { get { return new Vector3(0f, 0f, 0f); } }
        public static Vector3 One { get { return new Vector3(1f, 1f, 1f); } }
        public static Vector3 UnitX { get { return new Vector3(1f, 0f, 0f); } }
        public static Vector3 UnitY { get { return new Vector3(0f, 1f, 0f); } }
        public static Vector3 UnitZ { get { return new Vector3(0f, 0f, 1f); } }
        public static Vector3 Up { get { return new Vector3(0f, 1f, 0f); } }
        public static Vector3 Forward { get { return new Vector3(0f, 0f, -1f); } }

        public float Length() { float num = X * X + Y * Y + Z * Z; return (float)Math.Sqrt(num); }
        public float LengthSquared() { return X * X + Y * Y + Z * Z; }
        public void Normalize()
        {
            float num = X * X + Y * Y + Z * Z;
            float num2 = 1f / (float)Math.Sqrt(num);
            X *= num2; Y *= num2; Z *= num2;
        }
        public static Vector3 Normalize(Vector3 value)
        {
            float num = value.X * value.X + value.Y * value.Y + value.Z * value.Z;
            float num2 = 1f / (float)Math.Sqrt(num);
            Vector3 r; r.X = value.X * num2; r.Y = value.Y * num2; r.Z = value.Z * num2; return r;
        }
        public static Vector3 Cross(Vector3 vector1, Vector3 vector2)
        {
            Vector3 r;
            r.X = vector1.Y * vector2.Z - vector1.Z * vector2.Y;
            r.Y = vector1.Z * vector2.X - vector1.X * vector2.Z;
            r.Z = vector1.X * vector2.Y - vector1.Y * vector2.X;
            return r;
        }
        public static float Dot(Vector3 vector1, Vector3 vector2) { return vector1.X * vector2.X + vector1.Y * vector2.Y + vector1.Z * vector2.Z; }
        public static float Distance(Vector3 value1, Vector3 value2)
        {
            float num = value1.X - value2.X; float num2 = value1.Y - value2.Y; float num3 = value1.Z - value2.Z;
            float num4 = num * num + num2 * num2 + num3 * num3;
            return (float)Math.Sqrt(num4);
        }
        public static float DistanceSquared(Vector3 value1, Vector3 value2)
        {
            float num = value1.X - value2.X; float num2 = value1.Y - value2.Y; float num3 = value1.Z - value2.Z;
            return num * num + num2 * num2 + num3 * num3;
        }
        public static Vector3 Lerp(Vector3 value1, Vector3 value2, float amount)
        {
            Vector3 r;
            r.X = value1.X + (value2.X - value1.X) * amount;
            r.Y = value1.Y + (value2.Y - value1.Y) * amount;
            r.Z = value1.Z + (value2.Z - value1.Z) * amount;
            return r;
        }
        public static Vector3 Transform(Vector3 position, Matrix matrix)
        {
            float num = position.X * matrix.M11 + position.Y * matrix.M21 + position.Z * matrix.M31 + matrix.M41;
            float num2 = position.X * matrix.M12 + position.Y * matrix.M22 + position.Z * matrix.M32 + matrix.M42;
            float num3 = position.X * matrix.M13 + position.Y * matrix.M23 + position.Z * matrix.M33 + matrix.M43;
            Vector3 r; r.X = num; r.Y = num2; r.Z = num3; return r;
        }
        public static Vector3 operator -(Vector3 value) { Vector3 r; r.X = -value.X; r.Y = -value.Y; r.Z = -value.Z; return r; }
        public static Vector3 operator +(Vector3 value1, Vector3 value2) { Vector3 r; r.X = value1.X + value2.X; r.Y = value1.Y + value2.Y; r.Z = value1.Z + value2.Z; return r; }
        public static Vector3 operator -(Vector3 value1, Vector3 value2) { Vector3 r; r.X = value1.X - value2.X; r.Y = value1.Y - value2.Y; r.Z = value1.Z - value2.Z; return r; }
        public static Vector3 operator *(Vector3 value1, Vector3 value2) { Vector3 r; r.X = value1.X * value2.X; r.Y = value1.Y * value2.Y; r.Z = value1.Z * value2.Z; return r; }
        public static Vector3 operator *(Vector3 value, float scaleFactor) { Vector3 r; r.X = value.X * scaleFactor; r.Y = value.Y * scaleFactor; r.Z = value.Z * scaleFactor; return r; }
        public static Vector3 operator *(float scaleFactor, Vector3 value) { Vector3 r; r.X = value.X * scaleFactor; r.Y = value.Y * scaleFactor; r.Z = value.Z * scaleFactor; return r; }
        public static Vector3 operator /(Vector3 value1, Vector3 value2) { Vector3 r; r.X = value1.X / value2.X; r.Y = value1.Y / value2.Y; r.Z = value1.Z / value2.Z; return r; }
        public static Vector3 operator /(Vector3 value, float divider)
        {
            float num = 1f / divider;
            Vector3 r; r.X = value.X * num; r.Y = value.Y * num; r.Z = value.Z * num; return r;
        }
        public static bool operator ==(Vector3 value1, Vector3 value2) { return value1.X == value2.X && value1.Y == value2.Y && value1.Z == value2.Z; }
        public static bool operator !=(Vector3 value1, Vector3 value2) { return value1.X != value2.X || value1.Y != value2.Y || value1.Z != value2.Z; }
        public bool Equals(Vector3 other) { return X == other.X && Y == other.Y && Z == other.Z; }
        public override bool Equals(object obj) { return obj is Vector3 && Equals((Vector3)obj); }
        public override int GetHashCode() { return X.GetHashCode() + Y.GetHashCode() + Z.GetHashCode(); }
        public override string ToString() { return "{X:" + X.ToString() + " Y:" + Y.ToString() + " Z:" + Z.ToString() + "}"; }
    }

    public struct Vector4 : IEquatable<Vector4>
    {
        public float X;
        public float Y;
        public float Z;
        public float W;

        public Vector4(float x, float y, float z, float w) { X = x; Y = y; Z = z; W = w; }
        public Vector4(Vector3 value, float w) { X = value.X; Y = value.Y; Z = value.Z; W = w; }
        public Vector4(float value) { X = value; Y = value; Z = value; W = value; }
        public static Vector4 Zero { get { return new Vector4(0f, 0f, 0f, 0f); } }
        public static Vector4 One { get { return new Vector4(1f, 1f, 1f, 1f); } }
        public float Length() { float num = X * X + Y * Y + Z * Z + W * W; return (float)Math.Sqrt(num); }
        public float LengthSquared() { return X * X + Y * Y + Z * Z + W * W; }
        public bool Equals(Vector4 other) { return X == other.X && Y == other.Y && Z == other.Z && W == other.W; }
        public override bool Equals(object obj) { return obj is Vector4 && Equals((Vector4)obj); }
        public override int GetHashCode() { return X.GetHashCode() + Y.GetHashCode() + Z.GetHashCode() + W.GetHashCode(); }
        public static bool operator ==(Vector4 a, Vector4 b) { return a.Equals(b); }
        public static bool operator !=(Vector4 a, Vector4 b) { return !a.Equals(b); }
        public override string ToString() { return "{X:" + X.ToString() + " Y:" + Y.ToString() + " Z:" + Z.ToString() + " W:" + W.ToString() + "}"; }
    }

    public struct Matrix : IEquatable<Matrix>
    {
        public float M11, M12, M13, M14;
        public float M21, M22, M23, M24;
        public float M31, M32, M33, M34;
        public float M41, M42, M43, M44;

        public Matrix(float m11, float m12, float m13, float m14, float m21, float m22, float m23, float m24,
                      float m31, float m32, float m33, float m34, float m41, float m42, float m43, float m44)
        {
            M11 = m11; M12 = m12; M13 = m13; M14 = m14;
            M21 = m21; M22 = m22; M23 = m23; M24 = m24;
            M31 = m31; M32 = m32; M33 = m33; M34 = m34;
            M41 = m41; M42 = m42; M43 = m43; M44 = m44;
        }

        public static Matrix Identity { get { return new Matrix(1f, 0f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 0f, 1f); } }

        public static Matrix CreateLookAt(Vector3 cameraPosition, Vector3 cameraTarget, Vector3 cameraUpVector)
        {
            Vector3 vector = Vector3.Normalize(cameraPosition - cameraTarget);
            Vector3 vector2 = Vector3.Normalize(Vector3.Cross(cameraUpVector, vector));
            Vector3 vector3 = Vector3.Cross(vector, vector2);
            Matrix r;
            r.M11 = vector2.X; r.M12 = vector3.X; r.M13 = vector.X; r.M14 = 0f;
            r.M21 = vector2.Y; r.M22 = vector3.Y; r.M23 = vector.Y; r.M24 = 0f;
            r.M31 = vector2.Z; r.M32 = vector3.Z; r.M33 = vector.Z; r.M34 = 0f;
            r.M41 = 0f - Vector3.Dot(vector2, cameraPosition);
            r.M42 = 0f - Vector3.Dot(vector3, cameraPosition);
            r.M43 = 0f - Vector3.Dot(vector, cameraPosition);
            r.M44 = 1f;
            return r;
        }

        public static Matrix CreatePerspectiveFieldOfView(float fieldOfView, float aspectRatio, float nearPlaneDistance, float farPlaneDistance)
        {
            if (fieldOfView <= 0f || fieldOfView >= 3.141593f) throw new ArgumentOutOfRangeException("fieldOfView");
            if (nearPlaneDistance <= 0f) throw new ArgumentOutOfRangeException("nearPlaneDistance");
            if (farPlaneDistance <= 0f) throw new ArgumentOutOfRangeException("farPlaneDistance");
            if (nearPlaneDistance >= farPlaneDistance) throw new ArgumentOutOfRangeException("nearPlaneDistance");
            float num = 1f / (float)Math.Tan(fieldOfView * 0.5f);
            float num2 = num / aspectRatio;
            Matrix r;
            r.M11 = num2; r.M12 = r.M13 = r.M14 = 0f;
            r.M22 = num; r.M21 = r.M23 = r.M24 = 0f;
            r.M31 = r.M32 = 0f;
            r.M33 = farPlaneDistance / (nearPlaneDistance - farPlaneDistance);
            r.M34 = -1f;
            r.M41 = r.M42 = r.M44 = 0f;
            r.M43 = nearPlaneDistance * farPlaneDistance / (nearPlaneDistance - farPlaneDistance);
            return r;
        }

        public static Matrix CreateOrthographicOffCenter(float left, float right, float bottom, float top, float zNearPlane, float zFarPlane)
        {
            Matrix r;
            r.M11 = 2f / (right - left); r.M12 = r.M13 = r.M14 = 0f;
            r.M22 = 2f / (top - bottom); r.M21 = r.M23 = r.M24 = 0f;
            r.M33 = 1f / (zNearPlane - zFarPlane); r.M31 = r.M32 = r.M34 = 0f;
            r.M41 = (left + right) / (left - right);
            r.M42 = (top + bottom) / (bottom - top);
            r.M43 = zNearPlane / (zNearPlane - zFarPlane);
            r.M44 = 1f;
            return r;
        }

        public static Matrix CreateTranslation(float xPosition, float yPosition, float zPosition)
        {
            Matrix r = Identity; r.M41 = xPosition; r.M42 = yPosition; r.M43 = zPosition; return r;
        }
        public static Matrix CreateTranslation(Vector3 position) { return CreateTranslation(position.X, position.Y, position.Z); }
        public static Matrix CreateScale(float xScale, float yScale, float zScale)
        {
            Matrix r = Identity; r.M11 = xScale; r.M22 = yScale; r.M33 = zScale; return r;
        }
        public static Matrix CreateScale(float scale) { return CreateScale(scale, scale, scale); }
        public static Matrix CreateRotationZ(float radians)
        {
            float num = (float)Math.Cos(radians);
            float num2 = (float)Math.Sin(radians);
            Matrix r = Identity;
            r.M11 = num; r.M12 = num2; r.M21 = 0f - num2; r.M22 = num;
            return r;
        }

        public static Matrix Multiply(Matrix matrix1, Matrix matrix2)
        {
            Matrix r;
            r.M11 = matrix1.M11 * matrix2.M11 + matrix1.M12 * matrix2.M21 + matrix1.M13 * matrix2.M31 + matrix1.M14 * matrix2.M41;
            r.M12 = matrix1.M11 * matrix2.M12 + matrix1.M12 * matrix2.M22 + matrix1.M13 * matrix2.M32 + matrix1.M14 * matrix2.M42;
            r.M13 = matrix1.M11 * matrix2.M13 + matrix1.M12 * matrix2.M23 + matrix1.M13 * matrix2.M33 + matrix1.M14 * matrix2.M43;
            r.M14 = matrix1.M11 * matrix2.M14 + matrix1.M12 * matrix2.M24 + matrix1.M13 * matrix2.M34 + matrix1.M14 * matrix2.M44;
            r.M21 = matrix1.M21 * matrix2.M11 + matrix1.M22 * matrix2.M21 + matrix1.M23 * matrix2.M31 + matrix1.M24 * matrix2.M41;
            r.M22 = matrix1.M21 * matrix2.M12 + matrix1.M22 * matrix2.M22 + matrix1.M23 * matrix2.M32 + matrix1.M24 * matrix2.M42;
            r.M23 = matrix1.M21 * matrix2.M13 + matrix1.M22 * matrix2.M23 + matrix1.M23 * matrix2.M33 + matrix1.M24 * matrix2.M43;
            r.M24 = matrix1.M21 * matrix2.M14 + matrix1.M22 * matrix2.M24 + matrix1.M23 * matrix2.M34 + matrix1.M24 * matrix2.M44;
            r.M31 = matrix1.M31 * matrix2.M11 + matrix1.M32 * matrix2.M21 + matrix1.M33 * matrix2.M31 + matrix1.M34 * matrix2.M41;
            r.M32 = matrix1.M31 * matrix2.M12 + matrix1.M32 * matrix2.M22 + matrix1.M33 * matrix2.M32 + matrix1.M34 * matrix2.M42;
            r.M33 = matrix1.M31 * matrix2.M13 + matrix1.M32 * matrix2.M23 + matrix1.M33 * matrix2.M33 + matrix1.M34 * matrix2.M43;
            r.M34 = matrix1.M31 * matrix2.M14 + matrix1.M32 * matrix2.M24 + matrix1.M33 * matrix2.M34 + matrix1.M34 * matrix2.M44;
            r.M41 = matrix1.M41 * matrix2.M11 + matrix1.M42 * matrix2.M21 + matrix1.M43 * matrix2.M31 + matrix1.M44 * matrix2.M41;
            r.M42 = matrix1.M41 * matrix2.M12 + matrix1.M42 * matrix2.M22 + matrix1.M43 * matrix2.M32 + matrix1.M44 * matrix2.M42;
            r.M43 = matrix1.M41 * matrix2.M13 + matrix1.M42 * matrix2.M23 + matrix1.M43 * matrix2.M33 + matrix1.M44 * matrix2.M43;
            r.M44 = matrix1.M41 * matrix2.M14 + matrix1.M42 * matrix2.M24 + matrix1.M43 * matrix2.M34 + matrix1.M44 * matrix2.M44;
            return r;
        }
        public static Matrix operator *(Matrix matrix1, Matrix matrix2) { return Multiply(matrix1, matrix2); }

        public bool Equals(Matrix o)
        {
            return M11 == o.M11 && M12 == o.M12 && M13 == o.M13 && M14 == o.M14 && M21 == o.M21 && M22 == o.M22 && M23 == o.M23 && M24 == o.M24 &&
                   M31 == o.M31 && M32 == o.M32 && M33 == o.M33 && M34 == o.M34 && M41 == o.M41 && M42 == o.M42 && M43 == o.M43 && M44 == o.M44;
        }
        public override bool Equals(object obj) { return obj is Matrix && Equals((Matrix)obj); }
        public override int GetHashCode() { return M11.GetHashCode() + M22.GetHashCode() + M33.GetHashCode() + M44.GetHashCode(); }
        public static bool operator ==(Matrix a, Matrix b) { return a.Equals(b); }
        public static bool operator !=(Matrix a, Matrix b) { return !a.Equals(b); }
    }

    /// <summary>XNA 4.0 Color: packed R8G8B8A8 (R in the low byte).</summary>
    public struct Color : IEquatable<Color>
    {
        private uint packedValue;

        public Color(int r, int g, int b, int a)
        {
            if (((r | g | b | a) & -256) != 0)
            {
                r = ClampToByte32(r); g = ClampToByte32(g); b = ClampToByte32(b); a = ClampToByte32(a);
            }
            g <<= 8; b <<= 16; a <<= 24;
            packedValue = (uint)(r | g | b | a);
        }
        public Color(int r, int g, int b) : this(r, g, b, 255) { }
        public Color(float r, float g, float b, float a) { packedValue = PackHelper(r, g, b, a); }
        public Color(float r, float g, float b) { packedValue = PackHelper(r, g, b, 1f); }
        public Color(Vector4 vector) { packedValue = PackHelper(vector.X, vector.Y, vector.Z, vector.W); }
        public Color(Vector3 vector) { packedValue = PackHelper(vector.X, vector.Y, vector.Z, 1f); }

        static int ClampToByte32(int value) { if (value < 0) return 0; if (value > 255) return 255; return value; }
        static uint PackHelper(float x, float y, float z, float w)
        {
            uint num = PackUNorm(255f, x);
            uint num2 = PackUNorm(255f, y) << 8;
            uint num3 = PackUNorm(255f, z) << 16;
            uint num4 = PackUNorm(255f, w) << 24;
            return num | num2 | num3 | num4;
        }
        static uint PackUNorm(float bitmask, float value)
        {
            value *= bitmask;
            return (uint)ClampAndRound(value, 0f, bitmask);
        }
        static double ClampAndRound(float value, float min, float max)
        {
            if (value != value) return 0.0;
            if (value > 3.4028235e38f) return max;
            if (value < -3.4028235e38f) return min;
            if (value < min) return min;
            if (value > max) return max;
            return Math.Round(value);
        }

        public uint PackedValue { get { return packedValue; } set { packedValue = value; } }
        public byte R { get { return (byte)packedValue; } set { packedValue = (packedValue & 0xFFFFFF00u) | value; } }
        public byte G { get { return (byte)(packedValue >> 8); } set { packedValue = (packedValue & 0xFFFF00FFu) | ((uint)value << 8); } }
        public byte B { get { return (byte)(packedValue >> 16); } set { packedValue = (packedValue & 0xFF00FFFFu) | ((uint)value << 16); } }
        public byte A { get { return (byte)(packedValue >> 24); } set { packedValue = (packedValue & 0x00FFFFFFu) | ((uint)value << 24); } }

        public Vector4 ToVector4()
        {
            return new Vector4((float)R / 255f, (float)G / 255f, (float)B / 255f, (float)A / 255f);
        }
        public Vector3 ToVector3() { return new Vector3((float)R / 255f, (float)G / 255f, (float)B / 255f); }

        public static Color Lerp(Color value1, Color value2, float amount)
        {
            Vector4 a = value1.ToVector4(), b = value2.ToVector4();
            return new Color(a.X + (b.X - a.X) * amount, a.Y + (b.Y - a.Y) * amount, a.Z + (b.Z - a.Z) * amount, a.W + (b.W - a.W) * amount);
        }
        public static Color operator *(Color value, float scale)
        {
            uint p = value.packedValue;
            uint r = (byte)p, g = (byte)(p >> 8), b = (byte)(p >> 16), a = (byte)(p >> 24);
            scale *= 65536f;
            uint s = scale < 0f ? 0u : (scale > 16777215f ? 16777215u : (uint)scale);
            r = r * s >> 16; g = g * s >> 16; b = b * s >> 16; a = a * s >> 16;
            if (r > 255) r = 255; if (g > 255) g = 255; if (b > 255) b = 255; if (a > 255) a = 255;
            Color c; c.packedValue = r | (g << 8) | (b << 16) | (a << 24); return c;
        }

        static Color Packed(uint v) { Color c; c.packedValue = v; return c; }
        public static Color Transparent { get { return Packed(0u); } }
        public static Color Black { get { return Packed(0xFF000000u); } }
        public static Color White { get { return Packed(0xFFFFFFFFu); } }
        public static Color Red { get { return Packed(0xFF0000FFu); } }
        public static Color Lime { get { return Packed(0xFF00FF00u); } }
        public static Color Blue { get { return Packed(0xFFFF0000u); } }
        public static Color Yellow { get { return Packed(0xFF00FFFFu); } }
        public static Color Gray { get { return Packed(0xFF808080u); } }
        public static Color CornflowerBlue { get { return Packed(0xFFED9564u); } }

        public bool Equals(Color other) { return packedValue == other.packedValue; }
        public override bool Equals(object obj) { return obj is Color && Equals((Color)obj); }
        public override int GetHashCode() { return (int)packedValue; }
        public static bool operator ==(Color a, Color b) { return a.packedValue == b.packedValue; }
        public static bool operator !=(Color a, Color b) { return a.packedValue != b.packedValue; }
        public override string ToString()
        {
            return "{R:" + R.ToString() + " G:" + G.ToString() + " B:" + B.ToString() + " A:" + A.ToString() + "}";
        }
    }
}
