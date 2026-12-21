using UnityEngine;

[RequireComponent(typeof(InternalBattery))]
public class HeartRateScanner : PickableObject
{
    [SerializeField] private MeshRenderer screenRenderer;
    [SerializeField] private float maxDistance = 3f;
    [SerializeField, Min(.1f)] private float scanDuration = 2.5f;
    [SerializeField] private int highHeartRateThreshold = 110;
    [SerializeField] private int elevatedHeartRateThreshold = 90;
    [SerializeField] private Color highColor = Color.red;
    [SerializeField] private Color elevatedColor = Color.yellow;
    [SerializeField] private Color normalColor = Color.green;

    private InternalBattery internalBattery;
    private SuspectCharacter target;
    private float elapsed;
    private bool reported;
    private float nextRefresh;
    private readonly RaycastHit[] hits = new RaycastHit[32];
    private GoodCopBadCop.Equipment.PulseDisplay display;
    internal Transform Screen => screenRenderer ? screenRenderer.transform : null;

    protected override void Awake()
    {
        base.Awake();
        internalBattery = GetComponent<InternalBattery>();
    }

    public override void OnDestroy()
    {
        display?.Dispose();
        base.OnDestroy();
    }

    // Body slots are inactive placeholders. Only the carried pickup drives the arm animation.
    public override void OnEquipped(PlayerPickupController player)
    {
        if (isActiveAndEnabled) base.OnEquipped(player);
    }

    public override void OnUnequip(PlayerPickupController player)
    {
        if (isActiveAndEnabled) base.OnUnequip(player);
    }

    public override void OnDropped()
    {
        if (isUsing) OnStopUse();
        base.OnDropped();
    }

    public override string GetHeldUseVerb() => Loc.N("Scan");

    public override void OnStartUse()
    {
        if (isUsing || internalBattery.IsBatteryEmpty() || !screenRenderer) return;
        base.OnStartUse();
        playerPickupController.PlayerAnimationController.SetAnimBool("UsingTool", true);
        display ??= new GoodCopBadCop.Equipment.PulseDisplay(screenRenderer);
        nextRefresh = 0;
    }

    public override void OnStopUse()
    {
        ForceClearUseState();
    }

    public override void ForceClearUseState()
    {
        if (isUsing && playerPickupController != null)
            playerPickupController.PlayerAnimationController.SetAnimBool("UsingTool", false);
        base.ForceClearUseState();
        target = null;
        elapsed = 0;
        reported = false;
        display?.TurnOff();
    }

    private void Update()
    {
        if (!isUsing) return;
        internalBattery.DrainBattery();
        if (internalBattery.IsBatteryEmpty())
        {
            OnStopUse();
            return;
        }

        var suspect = GetTargetSuspect();
        if (suspect != target || !suspect)
        {
            target = suspect;
            elapsed = 0;
            reported = false;
        }

        if (target)
        {
            elapsed += Time.deltaTime;
            if (!reported && elapsed >= scanDuration)
            {
                reported = true;
                SuspectReactionController.Report(target, SuspectStimulus.HeartRateScanned);
            }
        }

        if (Time.time < nextRefresh) return;
        nextRefresh = Time.time + 1f / 30f;
        int bpm = target ? target.heartRateBpm : 0;
        Color color = bpm >= highHeartRateThreshold ? highColor :
            bpm >= elevatedHeartRateThreshold ? elevatedColor : normalColor;
        display.Draw(bpm, elapsed, Mathf.Clamp01(elapsed / scanDuration), color, internalBattery.GetBatteryLevel());
    }

    // Like the thermometer, read the closest suspect through the booth window.
    private SuspectCharacter GetTargetSuspect()
    {
        var cam = Camera.main;
        if (!cam) return null;
        var ray = cam.ViewportPointToRay(new Vector3(.5f, .5f, 0));
        int count = Physics.RaycastNonAlloc(ray, hits, maxDistance);
        float nearest = float.PositiveInfinity;
        SuspectCharacter closest = null;
        for (int i = 0; i < count; i++)
        {
            if (hits[i].distance >= nearest) continue;
            var suspect = hits[i].collider.GetComponentInParent<SuspectCharacter>();
            if (!suspect) continue;
            nearest = hits[i].distance;
            closest = suspect;
        }
        return closest;
    }

    public override string GetItemUseVerb(PlayerInteractionController player, PickableObject item) => Loc.N("Recharge");

    public override void InteractWithItem(PlayerInteractionController player, PickableObject item)
    {
        base.InteractWithItem(player, item);
        if (!item.GetComponent<Battery>() || internalBattery.GetBatteryLevel() >= 1f) return;
        internalBattery.Recharge(1f);
        player.pickupController.DestroyEquippedItem();
    }
}

namespace GoodCopBadCop.Equipment
{
    // The self-lit screen uses symbols and seven-segment digits, with no font or HUD dependency.
    internal sealed class PulseDisplay : System.IDisposable
    {
        private const int Width = 240, Height = 160;
        private const float SecondsPerPixel = 1f / 80;
        private static readonly int[] Digits = { 63, 6, 91, 79, 102, 109, 125, 7, 127, 111 };
        private static readonly string[] Heart = { "01100110", "11111111", "11111111", "01111110", "00111100", "00011000" };
        private readonly Color32[] pixels = new Color32[Width * Height];
        private readonly Color32[] grid = new Color32[Width * Height];
        private readonly Texture2D texture;
        private readonly MeshRenderer screen;
        private readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();

        public PulseDisplay(MeshRenderer screen)
        {
            this.screen = screen;
            texture = new Texture2D(Width, Height, TextureFormat.RGBA32, false)
                { wrapMode = TextureWrapMode.Clamp, name = "ECG" };
            for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                grid[y * Width + x] = y < 96 && (x % 12 == 0 || y % 12 == 0)
                    ? new Color32(24, 64, 55, 255) : new Color32(5, 25, 24, 255);
        }

        public void Dispose() => Object.Destroy(texture);

        public void TurnOff()
        {
            if (screen) screen.SetPropertyBlock(null);
        }

        public void Draw(int bpm, float elapsed, float progress, Color32 ink, float charge)
        {
            System.Array.Copy(grid, pixels, grid.Length);
            Color32 dim = new Color32(59, 111, 93, 255);
            int size = bpm > 0 && Mathf.Abs(Mathf.Repeat(elapsed * bpm / 60f, 1) - .32f) < .1f ? 5 : 4;
            for (int row = 0; row < Heart.Length; row++)
            for (int col = 0; col < 8; col++)
                if (Heart[row][col] == '1')
                    Rect(34 + (col - 4) * size, 128 + (2 - row) * size, size, size, bpm > 0 ? ink : dim);

            Rect(186, 121, 38, 18, dim);
            Rect(224, 126, 4, 8, dim);
            Rect(189, 124, 32, 12, grid[Width + 1]);
            Rect(190, 125, Mathf.RoundToInt(30 * Mathf.Clamp01(charge)), 10, ink);
            Rect(0, 96, Width, 3, dim);
            Rect(0, 96, Mathf.RoundToInt(Width * progress), 3, ink);

            if (progress < 1)
            {
                for (int i = 0; i < 3; i++) Rect(76 + i * 32, 125, 23, 6, dim);
            }
            else
            {
                int value = Mathf.Clamp(bpm, 0, 999);
                if (value >= 100) Digit(74, value / 100, ink);
                if (value >= 10) Digit(106, value / 10 % 10, ink);
                Digit(138, value % 10, ink);
            }

            int last = 36;
            for (int x = 4; x <= 234; x++)
            {
                float time = elapsed - (234 - x) * SecondsPerPixel;
                if (time < 0 || bpm <= 0) continue;
                int y = 36 + Mathf.RoundToInt(49 * PulseShape(time * bpm / 60f));
                if (x == 4) last = y;
                Rect(x, Mathf.Min(last, y) - 1, 3, Mathf.Abs(y - last) + 3, ink);
                last = y;
            }
            texture.SetPixels32(pixels);
            texture.Apply(false);
            properties.SetTexture("_BaseMap", texture);
            properties.SetColor("_BaseColor", Color.white);
            screen.SetPropertyBlock(properties);
        }

        private void Digit(int x, int value, Color32 color)
        {
            int mask = Digits[value];
            if ((mask & 1) != 0) Rect(x + 3, 145, 21, 6, color);
            if ((mask & 2) != 0) Rect(x + 21, 130, 6, 18, color);
            if ((mask & 4) != 0) Rect(x + 21, 108, 6, 18, color);
            if ((mask & 8) != 0) Rect(x + 3, 105, 21, 6, color);
            if ((mask & 16) != 0) Rect(x, 108, 6, 18, color);
            if ((mask & 32) != 0) Rect(x, 130, 6, 18, color);
            if ((mask & 64) != 0) Rect(x + 3, 125, 21, 6, color);
        }

        private void Rect(int x, int y, int width, int height, Color32 color)
        {
            for (int row = y; row < y + height; row++)
            for (int col = x; col < x + width; col++)
                pixels[row * Width + col] = color;
        }

        private static float PulseShape(float phase)
        {
            float t = phase - Mathf.Floor(phase);
            float p = Mathf.Exp(-Mathf.Pow((t - 0.12f) / 0.035f, 2f)) * 0.2f;
            float q = -Mathf.Exp(-Mathf.Pow((t - 0.28f) / 0.018f, 2f)) * 0.25f;
            float r = Mathf.Exp(-Mathf.Pow((t - 0.32f) / 0.018f, 2f));
            float s = -Mathf.Exp(-Mathf.Pow((t - 0.37f) / 0.024f, 2f)) * 0.35f;
            float twave = Mathf.Exp(-Mathf.Pow((t - 0.62f) / 0.08f, 2f)) * 0.3f;
            return p + q + r + s + twave;
        }
    }
}
