// PURPOSE: Handles generic item pickup, inventory transfer, held and dropped states, and the pickup prompt.
using UnityEngine;

public class PickupItem : MonoBehaviour
{
    // Name, pickup settings, and hand pose for this inventory item.
    [Header("Item Settings")]
    public string itemName = "Item";
    public float pickupRange = 2f;
    public KeyCode pickupKey = KeyCode.E;
    public Vector3 heldPositionOffset = new Vector3(0.3f, -0.2f, 0.5f);
    public Vector3 heldRotation = new Vector3(90f, 0f, 0f);

    public bool isPickedUp = false;
    public bool isHeld = false;
    public bool wasDropped = false;
    private bool showPrompt = false;
    private Camera playerCamera;

    // Gas uses a custom hold pose so it lines up with the player's hand.
    private static readonly Vector3 GasHeldPosition = new Vector3(0.6f, -1.1f, 1.05f);
    private static readonly Vector3 GasHeldRotation = new Vector3(15.5f, 0f, 0f);

    void Awake()
    {
        ApplyGasHeldPoseIfNeeded();
    }

    void OnValidate()
    {
        ApplyGasHeldPoseIfNeeded();
    }

    private void ApplyGasHeldPoseIfNeeded()
    {
        // Gas exists only in Chapter 2. Replace the generic small-item pose once,
        // while still allowing a manually customized pose to be kept.
        if (!string.Equals(itemName, "Gas", System.StringComparison.OrdinalIgnoreCase))
            return;

        Vector3 genericPosition = new Vector3(0.3f, -0.2f, 0.5f);
        Vector3 genericRotation = new Vector3(90f, 0f, 0f);
        if (heldPositionOffset == genericPosition && heldRotation == genericRotation)
        {
            heldPositionOffset = GasHeldPosition;
            heldRotation = GasHeldRotation;
        }
    }

    void Start()
    {
        playerCamera = Camera.main;
    }

    void Update()
    {
        if (isPickedUp) return;

        showPrompt = false;

        Ray ray = playerCamera.ScreenPointToRay(new Vector3(Screen.width / 2, Screen.height / 2));
        RaycastHit hit;

        if (Physics.Raycast(ray, out hit, pickupRange, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider.gameObject == gameObject || hit.collider.transform.IsChildOf(transform))
            {
                showPrompt = true;

                if (Input.GetKeyDown(pickupKey))
                    TryPickUp();
            }
        }
    }

    void TryPickUp()
    {
        if (Inventory.Instance.IsFull())
        {
            return;
        }

        bool added = Inventory.Instance.AddItem(gameObject);
        if (added)
        {
            RemoveGlowLight();

            isPickedUp = true;
            isHeld = true;
            wasDropped = false;
            showPrompt = false;

            FlashlightPickup flashlight = GetComponent<FlashlightPickup>();
            if (flashlight != null)
            {
                flashlight.ResetDroppedState();
            }

            DrawerInteraction drawer = GetComponentInParent<DrawerInteraction>();
            if (drawer != null)
            {
                drawer.SetBusy(true);
            }

            foreach (Collider c in GetComponentsInChildren<Collider>())
                c.enabled = false;

            Rigidbody rb = GetComponent<Rigidbody>();
            if (rb != null) rb.isKinematic = true;

            // Inventory.SetItemHeld keeps the newly selected item visible in the player's hand.

            ItemSubtitleTrigger st = GetComponent<ItemSubtitleTrigger>();
            if (st != null) st.OnPickedUp();
        }
    }

    public void RemoveGlowLight()
    {
        Transform glowLight = transform.Find("ItemGlowLight");
        if (glowLight != null)
        {
            Destroy(glowLight.gameObject);
        }
    }

    public void ResetItem()
    {
        isPickedUp = false;
        isHeld = false;
        
        RemoveGlowLight();
        
        foreach (Collider c in GetComponentsInChildren<Collider>())
        {
            c.enabled = true;
            c.isTrigger = false;
        }
        
        foreach (Renderer r in GetComponentsInChildren<Renderer>())
            r.enabled = true;
        
        Rigidbody rb = GetComponent<Rigidbody>();
        if (rb != null)
        {
            rb.isKinematic = false;
            rb.useGravity = true;
            rb.velocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
        }
        
        FlashlightPickup flashlight = GetComponent<FlashlightPickup>();
        if (flashlight != null)
        {
            flashlight.ResetDroppedState();
        }
    }

    void OnGUI()
    {
        if (!showPrompt || isPickedUp) return;

        string msg = Inventory.Instance.IsFull()
            ? "Bag is full!"
            : $"Press E to interact {itemName}";

        GUIStyle style = new GUIStyle();
        style.fontSize = 22;
        style.alignment = TextAnchor.MiddleCenter;
        style.normal.textColor = Color.white;

        GUIStyle shadow = new GUIStyle();
        shadow.fontSize = 22;
        shadow.alignment = TextAnchor.MiddleCenter;
        shadow.normal.textColor = Color.black;

        GUI.Label(new Rect(Screen.width / 2 - 199, Screen.height / 2 + 51, 400, 40), msg, shadow);
        GUI.Label(new Rect(Screen.width / 2 - 200, Screen.height / 2 + 50, 400, 40), msg, style);
    }
}
