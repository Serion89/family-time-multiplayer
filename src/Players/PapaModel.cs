using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>The body of another player: the big, bald man from the game's cover, in a T-shirt of the player's color.</summary>
    internal sealed class PapaModel
    {
        public readonly GameObject Root;
        private readonly MeshKit _kit = new MeshKit();
        private readonly Transform _hips, _chest, _head;
        private readonly Transform[] _shoulders = new Transform[2], _elbows = new Transform[2], _thighs = new Transform[2], _knees = new Transform[2];
        private float _phase, _speed, _crouch, _carry;

        public PapaModel(string name, Color shirtColor)
        {
            Root = new GameObject(name);
            Object.DontDestroyOnLoad(Root);
            Material skin = _kit.Paint(new Color(0.93f, 0.92f, 0.92f)), line = _kit.Paint(new Color(0.10f, 0.08f, 0.09f));
            Material shirt = _kit.Paint(shirtColor), trousers = _kit.Paint(new Color(0.25f, 0.23f, 0.26f)), shoes = _kit.Paint(new Color(0.15f, 0.11f, 0.09f));

            _hips = MeshKit.Pivot(Root.transform, 0f, 0.96f, 0f);
            _kit.Skin(_hips, trousers, new[] { new Ring(-0.13f, 0.12f, 0.09f), new Ring(-0.08f, 0.185f, 0.125f), new Ring(0.02f, 0.19f, 0.13f), new Ring(0.09f, 0.18f, 0.125f) }, 2.5f);

            _chest = MeshKit.Pivot(_hips, 0f, 0.04f, 0f);
            _kit.Skin(_chest, shirt, new[]
            {
                new Ring(-0.05f, 0.200f, 0.140f), new Ring(0.05f, 0.200f, 0.142f, 0.005f), new Ring(0.16f, 0.208f, 0.146f, 0.008f),
                new Ring(0.28f, 0.238f, 0.164f, 0.016f), new Ring(0.39f, 0.262f, 0.180f, 0.020f), new Ring(0.47f, 0.262f, 0.172f, 0.012f),
                new Ring(0.53f, 0.232f, 0.150f), new Ring(0.58f, 0.178f, 0.124f, -0.006f), new Ring(0.62f, 0.124f, 0.102f, -0.006f), new Ring(0.635f, 0.098f, 0.090f, -0.004f)
            }, 2.5f);
            _kit.Skin(_chest, skin, new[] { new Ring(0.56f, 0.094f, 0.086f), new Ring(0.65f, 0.086f, 0.082f), new Ring(0.74f, 0.078f, 0.078f, 0.006f) });

            _head = MeshKit.Pivot(_chest, 0f, 0.682f, 0.016f);
            BuildHead(skin, line);
            for (int i = 0; i < 2; i++)
            {
                float side = i == 0 ? -1f : 1f;
                BuildArm(i, side, skin, shirt);
                BuildLeg(i, side, trousers, shoes);
            }
        }

        private void BuildHead(Material skin, Material line)
        {
            _kit.Skin(_head, skin, new[]
            {
                new Ring(-0.012f, 0.040f, 0.034f, 0.058f), new Ring(0.010f, 0.062f, 0.066f, 0.038f), new Ring(0.045f, 0.080f, 0.094f, 0.018f),
                new Ring(0.090f, 0.088f, 0.108f, 0.006f), new Ring(0.140f, 0.092f, 0.114f), new Ring(0.190f, 0.095f, 0.118f, -0.004f),
                new Ring(0.240f, 0.093f, 0.116f, -0.008f), new Ring(0.285f, 0.080f, 0.100f, -0.010f), new Ring(0.315f, 0.055f, 0.070f, -0.012f),
                new Ring(0.330f, 0.020f, 0.028f, -0.012f)
            }, 2.35f);
            // The face is just -_-
            for (int i = 0; i < 2; i++)
            {
                float side = i == 0 ? -1f : 1f;
                Bar(line, side * 0.041f, 0.150f, 0.0995f, 0.050f, side * 25f);
                _kit.Ball(_head, skin, new Vector3(side * 0.097f, 0.138f, -0.008f), new Vector3(0.022f, 0.066f, 0.042f), new Vector3(-10f, side * -14f, 0f));
            }
            Bar(line, 0f, 0.076f, 0.1055f, 0.044f, 0f);
        }

        /// <summary>A flat stroke that sits in the head and sticks out a little.</summary>
        private void Bar(Material material, float x, float y, float z, float length, float turn)
        {
            Transform bar = _kit.Skin(_head, material, new[] { new Ring(-0.0065f, length * 0.5f, 0.012f), new Ring(0.0065f, length * 0.5f, 0.012f) }, 6f, false);
            bar.localPosition = new Vector3(x, y, z);
            bar.localRotation = Quaternion.Euler(0f, turn, 0f);
        }

        private void BuildArm(int index, float side, Material skin, Material shirt)
        {
            Transform shoulder = _shoulders[index] = MeshKit.Pivot(_chest, side * 0.246f, 0.470f, 0f);
            _kit.Skin(shoulder, shirt, new[]
            {
                new Ring(-0.235f, 0.086f, 0.088f), new Ring(-0.16f, 0.088f, 0.093f), new Ring(-0.07f, 0.092f, 0.099f), new Ring(0.00f, 0.084f, 0.094f),
                new Ring(0.045f, 0.058f, 0.070f), new Ring(0.066f, 0.022f, 0.030f)
            }, 2.2f);
            _kit.Skin(shoulder, skin, new[] { new Ring(-0.34f, 0.054f, 0.056f), new Ring(-0.28f, 0.066f, 0.068f), new Ring(-0.20f, 0.074f, 0.076f) });
            Transform elbow = _elbows[index] = MeshKit.Pivot(shoulder, 0f, -0.33f, 0f);
            _kit.Skin(elbow, skin, new[]
            {
                new Ring(-0.27f, 0.034f, 0.038f), new Ring(-0.20f, 0.043f, 0.047f), new Ring(-0.10f, 0.060f, 0.062f), new Ring(-0.03f, 0.060f, 0.061f), new Ring(0.03f, 0.050f, 0.052f)
            });
            _kit.Ball(elbow, skin, new Vector3(0f, -0.320f, 0.004f), new Vector3(0.064f, 0.130f, 0.108f));
            _kit.Ball(elbow, skin, new Vector3(side * -0.004f, -0.392f, 0.012f), new Vector3(0.052f, 0.112f, 0.096f), new Vector3(-12f, 0f, 0f));
            _kit.Ball(elbow, skin, new Vector3(side * -0.018f, -0.330f, 0.054f), new Vector3(0.032f, 0.086f, 0.034f), new Vector3(-28f, 0f, 0f));
        }

        private void BuildLeg(int index, float side, Material trousers, Material shoes)
        {
            Transform thigh = _thighs[index] = MeshKit.Pivot(_hips, side * 0.098f, -0.04f, 0f);
            _kit.Skin(thigh, trousers, new[]
            {
                new Ring(-0.46f, 0.068f, 0.072f), new Ring(-0.36f, 0.076f, 0.080f), new Ring(-0.20f, 0.092f, 0.098f), new Ring(-0.06f, 0.100f, 0.112f), new Ring(0.03f, 0.080f, 0.100f)
            }, 2.2f);
            Transform knee = _knees[index] = MeshKit.Pivot(thigh, 0f, -0.44f, 0f);
            _kit.Skin(knee, trousers, new[]
            {
                new Ring(-0.40f, 0.066f, 0.070f), new Ring(-0.30f, 0.064f, 0.068f), new Ring(-0.14f, 0.070f, 0.076f, -0.006f), new Ring(0.02f, 0.069f, 0.073f), new Ring(0.05f, 0.050f, 0.055f)
            }, 2.2f);
            _kit.Skin(knee, shoes, new[]
            {
                new Ring(-0.475f, 0.058f, 0.140f, 0.050f), new Ring(-0.445f, 0.062f, 0.145f, 0.050f), new Ring(-0.410f, 0.056f, 0.110f, 0.030f), new Ring(-0.375f, 0.050f, 0.062f)
            }, 2.4f);
        }

        public void Animate(float dt, float speed, float pitch, bool crouching, bool carrying)
        {
            _speed = Mathf.Lerp(_speed, speed, 1f - Mathf.Exp(-10f * dt));
            _crouch = Mathf.Lerp(_crouch, crouching ? 1f : 0f, 1f - Mathf.Exp(-12f * dt));
            _carry = Mathf.Lerp(_carry, carrying ? 1f : 0f, 1f - Mathf.Exp(-12f * dt));
            float walk = Mathf.Clamp01(_speed / 3f), run = Mathf.Clamp01((_speed - 4f) / 5f);
            _phase += dt * (1.6f + 7.5f * walk + 4f * run);
            float step = Mathf.Sin(_phase) * walk, breath = Mathf.Sin(_phase) * (1f - walk);

            for (int i = 0; i < 2; i++)
            {
                float side = i == 0 ? -1f : 1f, swing = step * side;
                float lift = Mathf.Max(0f, Mathf.Cos(_phase) * side) * walk; // the leg that moves forward bends
                float thigh = swing * (30f + 14f * run) - 58f * _crouch;
                float knee = 8f * walk + lift * (42f + 30f * run) + 96f * _crouch;
                _thighs[i].localRotation = Quaternion.Euler(thigh, 0f, side * 2f);
                _knees[i].localRotation = Quaternion.Euler(knee, 0f, 0f);
                float arm = -swing * (30f + 18f * run), elbow = -14f - 14f * walk - 50f * run;
                _shoulders[i].localRotation = Quaternion.Euler(Mathf.Lerp(arm, -48f, _carry), 0f, side * Mathf.Lerp(9f, 3f, _carry));
                _elbows[i].localRotation = Quaternion.Euler(Mathf.Lerp(elbow, -52f, _carry), Mathf.Lerp(0f, side * -20f, _carry), 0f);
            }
            _hips.localPosition = new Vector3(0f, 0.96f - 0.30f * _crouch + Mathf.Abs(Mathf.Cos(_phase)) * 0.035f * walk, -0.06f * _crouch);
            _hips.localRotation = Quaternion.Euler(4f * walk + 9f * run, step * 6f, 0f);
            _chest.localRotation = Quaternion.Euler(24f * _crouch + breath * 0.8f, -step * 11f, 0f);
            float look = Mathf.Clamp(pitch, -50f, 50f);
            _head.localRotation = Quaternion.Euler(look - 24f * _crouch - 4f * walk - 9f * run, step * 5f, 0f);
        }

        public void Dispose()
        {
            Object.Destroy(Root);
            _kit.Dispose();
        }
    }
}
