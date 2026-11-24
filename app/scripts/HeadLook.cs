using System;
using Godot;

/// <summary>
/// Turns a character's head toward what it targets, as the client does: an extra rotation of the head bone after the
/// animation, limited and smoothed. Works in skeleton space without knowing the bone's axes: the rotation turns the
/// creature's forward toward the target.
/// </summary>
public partial class HeadLook : SkeletonModifier3D
{
    public Node3D Body = null!;          // the creature node (faces its +X)
    public Func<Vector3?>? Target;       // world point to look at, null: straight
    private int _head = -1, _neck = -1;
    private float _yaw, _pitch;
    private const float MaxYaw = 1.1f, MaxPitch = 0.45f;

    public static HeadLook? Attach(Node3D model, Node3D body)
    {
        Skeleton3D? sk = null;
        foreach (var s in NpcModels.FindAll<Skeleton3D>(model)) { sk = s; break; }
        if (sk is null) return null;
        var look = new HeadLook { Body = body };
        for (int i = 0; i < sk.GetBoneCount(); i++)
        {
            string n = sk.GetBoneName(i).Replace(' ', '_').ToLowerInvariant();
            if (n == "bip01_head") look._head = i;
            else if (n == "bip01_neck") look._neck = i;
        }
        if (look._head < 0) return null;
        sk.AddChild(look);
        return look;
    }

    public override void _ProcessModificationWithDelta(double delta)
    {
        var sk = GetSkeleton();
        if (sk is null || !IsInstanceValid(Body)) return;
        float wantYaw = 0, wantPitch = 0;
        var head = sk.GetBoneGlobalPose(_head);
        var headWorld = sk.GlobalTransform * head.Origin;
        if (Target?.Invoke() is { } t && t.DistanceSquaredTo(headWorld) > 0.01f)
        {
            var fwd = Body.GlobalBasis.X.Normalized();
            var up = Body.GlobalBasis.Y.Normalized();
            var d = (t - headWorld).Normalized();
            var flat = (d - up * d.Dot(up));
            if (flat.LengthSquared() > 1e-6f)
            {
                flat = flat.Normalized();
                wantYaw = fwd.SignedAngleTo(flat, up);
                wantPitch = Mathf.Asin(Math.Clamp(d.Dot(up), -1, 1));
            }
            // behind the back: look straight (the client does not twist the neck around)
            if (Math.Abs(wantYaw) > 2.0f) wantYaw = wantPitch = 0;
            wantYaw = Math.Clamp(wantYaw, -MaxYaw, MaxYaw);
            wantPitch = Math.Clamp(wantPitch, -MaxPitch, MaxPitch);
        }
        float k = 1 - Mathf.Exp(-(float)delta * 6);
        _yaw += (wantYaw - _yaw) * k;
        _pitch += (wantPitch - _pitch) * k;
        if (Math.Abs(_yaw) < 1e-3f && Math.Abs(_pitch) < 1e-3f) return;
        // axes of the body in skeleton space
        var inv = sk.GlobalTransform.Basis.Inverse();
        var upS = (inv * Body.GlobalBasis.Y).Normalized();
        var fwdS = (inv * Body.GlobalBasis.X).Normalized();
        var sideS = fwdS.Cross(upS).Normalized();
        void Turn(int bone, float share)
        {
            if (bone < 0) return;
            var pose = sk.GetBoneGlobalPose(bone);
            var rot = new Basis(upS, _yaw * share) * new Basis(sideS, _pitch * share);
            var global = rot * new Basis(pose.Basis.GetRotationQuaternion());
            int parent = sk.GetBoneParent(bone);
            var parentRot = parent >= 0 ? sk.GetBoneGlobalPose(parent).Basis.GetRotationQuaternion() : Quaternion.Identity;
            sk.SetBonePoseRotation(bone, (parentRot.Inverse() * global.GetRotationQuaternion()).Normalized());
        }
        Turn(_neck, 0.35f);
        Turn(_head, _neck >= 0 ? 0.65f : 1f);
    }
}
