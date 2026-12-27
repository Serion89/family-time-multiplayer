using GAT;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>
    /// A personal pup and Wolf Mama that follow one player. Decoration only: they are not part of the world or
    /// its saves, and every machine moves them on its own, so they cost no bandwidth.
    /// </summary>
    internal sealed class Companions
    {
        private static readonly string[] Lines =
        {
            "Papa!", "Papa, look!", "Wait for me, Papa!", "I love you, Papa!", "Play with me, Papa?", "Over here, Papa!"
        };

        private sealed class Follower
        {
            public Vector3 Position;
            public float Yaw, Speed, Phase;
            public bool Placed;

            public void Follow(Vector3 goal, float topSpeed, float stopDistance, float dt)
            {
                Vector3 path = goal - Position;
                path.y = 0f;
                float distance = path.magnitude;
                if (!Placed || distance > 25f)
                {
                    Position = goal;
                    Speed = 0f;
                    Placed = true;
                }
                else
                {
                    float wanted = distance > stopDistance ? Mathf.Clamp((distance - stopDistance) * 2.5f, 0.8f, topSpeed) : 0f;
                    Speed = Mathf.Lerp(Speed, wanted, 1f - Mathf.Exp(-8f * dt));
                    if (distance > 0.05f && Speed > 0.05f)
                    {
                        Position += path / distance * Mathf.Min(Speed * dt, distance);
                        Yaw += Mathf.DeltaAngle(Yaw, Mathf.Atan2(path.x, path.z) * 57.29578f) * (1f - Mathf.Exp(-9f * dt));
                    }
                }
                float ground = World.heightfield == null ? goal.y : World.heightfield.GetWorldHeight(Position.x, Position.z);
                // On floors and stairs the owner stands higher than the terrain.
                Position.y = Mathf.Max(ground, Mathf.Abs(goal.y - ground) > 0.6f ? goal.y : ground);
            }
        }

        public string PupLine = "";
        public float PupLineUntil;
        public readonly string PupName;

        private readonly MeshKit _kit = new MeshKit();
        private readonly Follower _pup = new Follower(), _mama = new Follower();
        private readonly GameObject _pupRoot;
        private readonly Transform _pupBody;
        private GameObject _mamaRoot;
        private Animator _mamaAnimator;
        private float _nextMamaTry, _nextLine, _hop;

        public Companions(PlayerInfo owner)
        {
            PupName = owner.Name + "'s pup";
            _nextLine = Time.unscaledTime + Random.Range(10f, 30f);
            _pupRoot = new GameObject("FamilyTimeMP pup " + owner.Id);
            Object.DontDestroyOnLoad(_pupRoot);
            _pupBody = MeshKit.Pivot(_pupRoot.transform, 0f, 0f, 0f);
            // The look of a real pup of the game. Real ones live on the GPU and cannot be copied as an object.
            Template pup = World.gat == null || World.commandOwnershipService == null ? null : World.gat.GetTemplate(World.commandOwnershipService.WorkerTemplateIndex);
            Mesh mesh = pup == null ? null : pup.GetPrimaryMesh();
            Material material = mesh == null || pup.material == null ? null : _kit.Character(pup.material.GetTexture("_MainTex"));
            if (material == null) return;
            _pupBody.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            _pupBody.gameObject.AddComponent<MeshRenderer>().sharedMaterial = material;
        }

        public bool Visible { get { return _pupRoot.activeSelf; } }

        public Vector3 PupPosition { get { return _pup.Position; } }

        public static string RandomLine() { return Lines[Random.Range(0, Lines.Length)]; }

        public void Call(string line)
        {
            PupLine = line;
            PupLineUntil = Time.unscaledTime + 4f;
            _hop = 0.6f;
            if (World.speechManager != null) World.speechManager.PlaySpeech(_pup.Position + Vector3.up * 0.5f, AudioGroupEnum.WOOF, -1);
        }

        public void Tick(float dt, Vector3 owner, float ownerYaw, bool visible)
        {
            if (_pupRoot.activeSelf != visible) _pupRoot.SetActive(visible);
            if (_mamaRoot != null && _mamaRoot.activeSelf != visible) _mamaRoot.SetActive(visible);
            if (!visible) return;
            Quaternion facing = Quaternion.Euler(0f, ownerYaw, 0f);
            _pup.Follow(owner + facing * new Vector3(1.2f, 0f, -0.7f), 7f, 0.8f, dt);
            _mama.Follow(owner + facing * new Vector3(-1.7f, 0f, -1.2f), 6f, 1.2f, dt);
            AnimatePup(dt);
            AnimateMama();
            if (Time.unscaledTime > _nextLine)
            {
                _nextLine = Time.unscaledTime + Random.Range(35f, 80f);
                Call(RandomLine());
            }
        }

        private void AnimatePup(float dt)
        {
            float walk = Mathf.Clamp01(_pup.Speed / 3f);
            _pup.Phase += dt * (3f + 13f * walk);
            _hop = Mathf.Max(0f, _hop - dt);
            _pupRoot.transform.position = _pup.Position;
            _pupRoot.transform.rotation = Quaternion.Euler(0f, _pup.Yaw, 0f);
            // Waddling in little hops.
            float hop = Mathf.Abs(Mathf.Sin(_pup.Phase)) * 0.09f * walk + Mathf.Abs(Mathf.Sin(_hop * 10f)) * 0.2f;
            _pupBody.localPosition = new Vector3(0f, hop, 0f);
            _pupBody.localRotation = Quaternion.Euler(9f * walk, 0f, Mathf.Sin(_pup.Phase) * 9f * walk + Mathf.Sin(Time.unscaledTime * 1.7f) * 1.5f * (1f - walk));
            float squash = 1f + Mathf.Sin(Time.unscaledTime * 2.6f) * 0.012f;
            _pupBody.localScale = new Vector3(2f - squash, squash, 2f - squash);
        }

        private void AnimateMama()
        {
            if (_mamaRoot == null)
            {
                if (Time.unscaledTime < _nextMamaTry) return;
                _nextMamaTry = Time.unscaledTime + 5f;
                CloneMama();
                if (_mamaRoot == null) return;
            }
            _mamaRoot.transform.position = _mama.Position;
            _mamaRoot.transform.rotation = Quaternion.Euler(0f, _mama.Yaw, 0f);
            if (_mamaAnimator != null) _mamaAnimator.SetFloat(ForwardParameter, Mathf.Clamp01(_mama.Speed / 4.5f));
        }

        private static readonly int ForwardParameter = Animator.StringToHash("Forward");

        // Copies the look of the real Wolf Mama without her scripts. Below an inactive parent no script of the copy
        // runs, so WolfMama.ActiveInstance and the story stay untouched.
        private void CloneMama()
        {
            WolfMama original = WolfMama.ActiveInstance;
            if (original == null) return;
            GameObject holder = new GameObject("FamilyTimeMP clone holder");
            holder.SetActive(false);
            try
            {
                GameObject copy = Object.Instantiate(original.gameObject, holder.transform, false);
                // Some scripts require others, so removing them can take several rounds.
                for (int round = 0; round < 6; round++)
                {
                    MonoBehaviour[] scripts = copy.GetComponentsInChildren<MonoBehaviour>(true);
                    if (scripts.Length == 0) break;
                    for (int i = scripts.Length - 1; i >= 0; i--) if (scripts[i] != null) Object.DestroyImmediate(scripts[i]);
                }
                if (copy.GetComponentsInChildren<MonoBehaviour>(true).Length > 0) return;
                copy.name = "FamilyTimeMP Wolf Mama";
                _mamaAnimator = copy.GetComponentInChildren<Animator>(true);
                copy.transform.SetParent(null, false);
                Object.DontDestroyOnLoad(copy);
                _mamaRoot = copy;
            }
            finally { Object.Destroy(holder); }
        }

        public void Dispose()
        {
            Object.Destroy(_pupRoot);
            if (_mamaRoot != null) Object.Destroy(_mamaRoot);
            _kit.Dispose();
        }
    }
}
