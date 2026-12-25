using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Cinemachine;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

public class Player : MonoBehaviour {

    private GameInput gameInput;
    public StatsSO stats;

    #region Managers
    private HealthManager healthManager;
    private ManaManager manaManager;
    private MeleeManager meleeManager;
    private SkillManager skillManager;
    private MovementManager movementManager;
    #endregion


    #region Interaction Variables
    public LayerMask interactableLayer;
    public float interactRadius = 1.0f;
    public Transform interactPoint;
    #endregion

    #region The Internal Stuff
    private Vector2 moveDirection;
    private Vector2 lastAimDirection;
    private Transform aimPoint;
    private Vector3 neutralCastPosition;
    private Quaternion neutralCastRotation;
    private bool orbitAim;
    private bool usingStick;
    private Vector2 stickAtMouseMove;
    private Vector2 orbitDirection;
    private SpriteRenderer bodySprite;
    private bool savedFlip;
    private readonly List<(SpriteRenderer sprite, bool flipY, float? offsetY)> castArt = new();
    #endregion

    void Awake() {
        InitializeComponents();

        var theCam = FindAnyObjectByType<CinemachineVirtualCamera>();
        theCam.Follow = this.transform;
        if (gameInput == null) gameInput = FindAnyObjectByType<GameInput>();
    }
    void Update() {

        if (Input.GetKeyDown(KeyCode.T)) {
            TimeDilationManager.Instance.SetTimeDilation(0.3f, 5f);
        }

        if (Input.GetKeyDown(KeyCode.Y)) {
            TimeDilationManager.Instance.StartTimeDilation(0.3f);
        }

        if (Input.GetKeyUp(KeyCode.Y)) {
            TimeDilationManager.Instance.StopTimeDilation();
        }

        // Capture the authored pose before any aiming mode moves the point.
        if (aimPoint == null && skillManager != null && skillManager.castPoint != null) {
            aimPoint = skillManager.castPoint;
            aimPoint.GetLocalPositionAndRotation(out neutralCastPosition, out neutralCastRotation);
        }
        UpdateAimMode();
        switch (GameManager.Instance.movementControls) {
            case GameManager.MovementControls.Platformer:
            HandlePlatformerMovement();
            if (!orbitAim) HandleAngledAim();
            break;

            case GameManager.MovementControls.TopDown:
            HandleTopDownMovement();
            if (!orbitAim) HandleAiming360();
            break;

            case GameManager.MovementControls.Runner:
            HandleRunnerMovement();
            if (!orbitAim) HandleAngledAim();
            break;
        }
        if (orbitAim) UpdateOrbitAim();
        if (meleeManager != null) {
            HandleMelee();
        }
        if (skillManager != null) {
            HandleSkillSelect();
            HandleSkillUse();
        }
        HandleInteractions();
        
    }
    private void FixedUpdate() {
        movementManager.UpdatePosition();
    }

    private void InitializeComponents() {
        TryGetComponent<HealthManager>(out healthManager);
        if (healthManager != null) {
            healthManager.stats = stats;
            healthManager.OnHealthDepleted += HandleDeath;
        }
        TryGetComponent<ManaManager>(out manaManager);
        if (manaManager != null) {
            manaManager.stats = stats;
        }
        TryGetComponent<MovementManager>(out movementManager);
        if (movementManager != null) {
            movementManager.stats = stats;
        }
        TryGetComponent<MeleeManager>(out meleeManager);
        TryGetComponent<SkillManager>(out skillManager);

    }

    #region Movement
    private void GetMovementInput() {
        switch (GameManager.Instance.movementControls) {
            case GameManager.MovementControls.Platformer:
                moveDirection = gameInput.GetMovementDirection();
            break;

            case GameManager.MovementControls.TopDown:
                moveDirection = gameInput.GetMovementDirection();
            break;
        }
    }
    public void GetJumpInput() {
        if (skillManager != null && skillManager.IsConcentrating) return;

        if (gameInput.JumpPressed()) {
            movementManager.TryJump();
        }
    }

    private void HandlePlatformerMovement() {
        movementManager.CheckGrounded();
        movementManager.HandleFalling(gameInput.JumpHeld());
        GetJumpInput();
        GetMovementInput();

        movementManager.UpdateHorizontalMovement(moveDirection, skillManager != null && skillManager.IsConcentrating);
        if (!orbitAim) movementManager.FlipPlayerSprite(moveDirection, skillManager != null && skillManager.IsConcentrating);
    }
    private void HandleTopDownMovement() {
        movementManager.CheckGrounded();
        GetMovementInput();

        movementManager.UpdateHorizontalMovement(moveDirection, skillManager.IsConcentrating);
        movementManager.UpdateVerticalMovement(moveDirection, skillManager.IsConcentrating);
        if (!orbitAim) movementManager.FlipPlayerSprite(lastAimDirection, skillManager.IsConcentrating);
    }
    private void HandleRunnerMovement() {
        movementManager.CheckGrounded();
        movementManager.HandleFalling(gameInput.JumpHeld());
        GetJumpInput();
        moveDirection = Vector2.right;
        movementManager.UpdateHorizontalMovement(moveDirection, skillManager.IsConcentrating);
    }
    #endregion

    #region Interactions
    private void HandleInteractions() {
        if (gameInput.InteractPressed()) {
            CheckForInteractable();
        }
    }
    private void CheckForInteractable() {
        Collider2D[] hitColliders = Physics2D.OverlapCircleAll(interactPoint.position, interactRadius, interactableLayer);
        foreach (Collider2D hitCollider in hitColliders) {
            if (hitCollider.TryGetComponent(out IInteractable interactable)){
                interactable.Interact(gameObject);
            }
        }
    }
    void OnDrawGizmosSelected() {
        Gizmos.color = Color.blue;
        Gizmos.DrawWireSphere(interactPoint.position, interactRadius);
    } 
    #endregion

    #region Melee Section
    void HandleMelee() {
        if (gameInput.AttackPressed()) {
            meleeManager.TryMelee();
        }
    } 
    #endregion

    #region Skill Section
    private void UpdateAimMode() {
        bool useOrbit = GameManager.Instance.aimingControls == GameManager.AimingControls.Aim360
            && GameManager.Instance.movementControls != GameManager.MovementControls.Enemy;
        if (useOrbit == orbitAim) return;
        orbitAim = useOrbit;
        if (orbitAim) {
            usingStick = false;
            stickAtMouseMove = Vector2.zero;
            orbitDirection = Vector2.zero;
            if (aimPoint == null) return;
            // Only the authored CastPoint graphics, never spawned spell effects.
            RememberCastArt(aimPoint);
            RememberCastArt(aimPoint.Find("CastPoint Sprite"), mirrorOffset: true);
            RememberCastArt(aimPoint.Find("CastPoint Sprite (1)"), mirrorOffset: true);
            RememberCastArt(aimPoint.Find("CastPoint Sprite (2)"), mirrorOffset: true);
            RememberCastArt(aimPoint.Find("CastPointSprite Focus"));
            foreach (var sprite in GetComponentsInChildren<SpriteRenderer>()) {
                if (sprite.transform.IsChildOf(aimPoint)) continue;
                bodySprite = sprite;
                savedFlip = sprite.flipX;
                break;
            }
        } else {
            if (aimPoint != null) aimPoint.SetLocalPositionAndRotation(neutralCastPosition, neutralCastRotation);
            if (bodySprite != null) bodySprite.flipX = savedFlip;
            SetCastArtFlip(false);
            castArt.Clear();
            bodySprite = null;
        }
    }

    private void RememberCastArt(Transform visual, bool mirrorOffset = false) {
        if (visual != null && visual.TryGetComponent<SpriteRenderer>(out var sprite) && sprite.sprite != null)
            castArt.Add((sprite, sprite.flipY, mirrorOffset ? visual.localPosition.y : (float?)null));
    }

    private void SetCastArtFlip(bool inverted) {
        foreach (var art in castArt) {
            if (art.sprite == null) continue;
            art.sprite.flipY = art.flipY ^ inverted;
            // Big Green's three visual children form one image. Mirror their spacing too.
            if (!art.offsetY.HasValue) continue;
            var visual = art.sprite.transform;
            Vector3 offset = visual.localPosition;
            float y = inverted ? -art.offsetY.Value : art.offsetY.Value;
            if (offset.y == y) continue;
            offset.y = y;
            visual.localPosition = offset;
        }
    }

    private void SelectAimSource(Vector2 stick, bool mouseMoved) {
        // A held movement stick should not immediately reclaim aim after a mouse move.
        if (mouseMoved) {
            usingStick = false;
            stickAtMouseMove = stick;
        }
        if (stick.sqrMagnitude < 0.04f) {
            stickAtMouseMove = Vector2.zero;
            return; // Keep the last direction when the stick returns to centre.
        }
        if (!usingStick && !mouseMoved) {
            bool pushed = stick.magnitude > stickAtMouseMove.magnitude + 0.15f;
            bool turned = Vector2.Dot(stick.normalized, stickAtMouseMove.normalized) < 0.98f;
            usingStick = pushed || turned;
        }
        if (usingStick) orbitDirection = stick.normalized;
    }

    private void UpdateOrbitAim() {
        if (aimPoint == null) return;
        var mouse = UnityEngine.InputSystem.Mouse.current;
        var pad = UnityEngine.InputSystem.Gamepad.current;
        // The Move and ElementMenuNavigation composites quantize the same stick to eight directions.
        Vector2 stick = pad != null ? pad.leftStick.ReadValue() : Vector2.zero;
        SelectAimSource(stick, mouse != null && mouse.delta.ReadValue().sqrMagnitude > 0f);

        Vector3 pivot = transform.position;
        Vector3 authored = transform.TransformPoint(neutralCastPosition);
        pivot.z = authored.z;
        if (!usingStick && mouse != null) {
            var camera = Camera.main;
            if (camera != null) {
                Ray ray = camera.ScreenPointToRay(mouse.position.ReadValue());
                var plane = new Plane(Vector3.forward, pivot);
                if (plane.Raycast(ray, out float distance)) {
                    Vector2 offset = ray.GetPoint(distance) - pivot;
                    if (offset.sqrMagnitude > 0.000001f) orbitDirection = offset.normalized;
                }
            }
        }
        Vector2 aim = orbitDirection;
        if (aim == Vector2.zero) return;

        // Measure from the pivot even when the cursor is inside the orbit.
        aimPoint.position = pivot + (Vector3)aim * (authored - pivot).magnitude;

        if (bodySprite != null && Mathf.Abs(aim.x) > 0.0001f)
            bodySprite.flipX = savedFlip ^ (aim.x * bodySprite.transform.right.x < 0f);

        // ProjectileSkill aligns projectile up with CastPoint.up, then ProjectileBehaviour
        // travels along right with the parent's facing sign. Keep world right on target for recoil.
        bool reversed = aimPoint.parent.localRotation.eulerAngles.y == 180f;
        Vector3 up = new Vector3(-aim.y, aim.x, 0f);
        aimPoint.rotation = reversed
            ? Quaternion.LookRotation(Vector3.back, -up)
            : Quaternion.LookRotation(Vector3.forward, up);

        // Keep the previous flip for vertical aim. World up includes the mirrored root.
        if (Mathf.Abs(aim.x) > 0.0001f) {
            SetCastArtFlip(aimPoint.up.y < 0f);
        }
    }


    private void HandleAiming360() {
        Vector2 aimDirection = gameInput.GetSchoolMenuDirection();  // Gets the direction vector from the stick input

        if (aimDirection != Vector2.zero) {
            lastAimDirection = aimDirection;
        }
        else if (moveDirection != Vector2.zero) {
            lastAimDirection = moveDirection;
        }

        float angle = Mathf.Atan2(lastAimDirection.y, lastAimDirection.x) * Mathf.Rad2Deg;

        // Check if the player is facing right or left and adjust the angle accordingly
        if (!movementManager.isFacingRight) {
            angle = 180 - angle;
        }

        // Calculate the new position of the cast point around the parent
        Vector3 offset = new Vector3(Mathf.Cos(angle * Mathf.Deg2Rad), Mathf.Sin(angle * Mathf.Deg2Rad), 0) * 1.5f;
        skillManager.castPoint.localPosition = offset;

        // Rotate the cast point to face the direction of the stick input
        skillManager.castPoint.localRotation = Quaternion.Euler(0, 0, angle);
    }
    private void HandleAngledAim() {
        if (aimPoint == null) return;
        float input = skillManager.currentSkillInstance?.CanAim == true
            ? gameInput.GetAimDirectionPlatformer() : 0f;
        var manager = GameManager.Instance;
        float angle = input > 0 && manager.allowUpwardAim ? 30f
            : input < 0 && manager.allowDownwardAim ? -30f : 0f;

        // The player root already mirrors the local angle when facing left.
        Quaternion tilt = Quaternion.AngleAxis(angle, Vector3.forward);
        aimPoint.SetLocalPositionAndRotation(
            tilt * neutralCastPosition, tilt * neutralCastRotation);
    }

    private void HandleSkillSelect() {
        if (gameInput.ElementMenuPressed()) {
            skillManager.HandleElementSelect();
        }
        if (gameInput.SchoolMenuPressed()) {
            skillManager.HandleSchoolSelect();
        }

        if (gameInput.ElementMenuHeld()) {
        }
        if (gameInput.SchoolMenuHeld()) {
        }

        if (gameInput.ElementMenuReleased()) {
        }
        if (gameInput.SchoolMenuReleased()) {
        }
    }
    public void HandleSkillUse() {
        if (gameInput.CastPressed()) {
            skillManager.CastPressed();
        }

        if (gameInput.CastHeld()) {
            skillManager.CastHeld();
        }

        if (gameInput.CastReleased()) {
            skillManager.CastReleased();
        }
    }
    #endregion

    private void HandleDeath() {
        Destroy(gameObject);
    }
}