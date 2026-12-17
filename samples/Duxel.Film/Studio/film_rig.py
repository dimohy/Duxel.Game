"""Small frame-independent armature helper for Studio's trusted Blender builders.

All positions are in armature space. A joint frame has +Z along a limb, and the
bone itself uses Blender's +Y convention. The rig need not face the camera.
"""
from dataclasses import dataclass
from math import floor, pi, sqrt, sin, isfinite
import bpy
from mathutils import Matrix, Vector, Quaternion, Euler

_AXIS = Matrix.Rotation(pi / 2, 4, 'X')


def transform(point, rotation=None):
    move = Matrix.Translation(Vector(point))
    if rotation is None:
        return move
    if isinstance(rotation, (tuple, list)):
        rotation = Euler(rotation)
    return move @ rotation.to_matrix().to_4x4()


def segment(start, end, reference=(0, 0, 1)):
    delta = Vector(end) - Vector(start)
    if delta.length < 1e-7:
        raise ValueError('Coincident joint and end effector')
    return transform(start, Vector(reference).rotation_difference(delta))


def two_bone(start, goal, pole, first, second):
    """Analytical IK, with a projected target on failure. The caller can check the residual."""
    start, goal, pole = map(Vector, (start, goal, pole))
    axis = goal - start
    if min(first, second, axis.length) < .00001:
        raise ValueError('Expected positive segment lengths and distinct endpoints.')
    distance = min(first + second - 1e-6, max(abs(first - second) + 1e-6, axis.length))
    axis.normalize()
    along = (first**2 - second**2 + distance**2) / (2 * distance)
    reach = sqrt(max(0., first**2 - along**2))
    normal = pole - axis * pole.dot(axis)
    if normal.length < .00001:
        raise ValueError('The pole direction is collinear with the IK chain.')
    return start + axis * along + normal.normalized() * reach, start + axis * distance


@dataclass(frozen=True)
class Step:
    offset: float
    height: float
    swing: float
    planted: bool


def stride(cycles, phase, length, rise, stance=.62):
    """Arc-length gait. Add length * cycles to forward travel in character space.

    A point in stance has a constant world position, even across a change of
    speed. Set length to the forward travel per full cycle of the same foot.
    """
    if not 0.0 < stance < 1.0 or length <= 0 or rise < 0:
        raise ValueError('Invalid stride.')
    u = cycles - phase
    u -= floor(u)
    if u <= stance:
        return Step((stance / 2 - u) * length, 0., 0., True)
    s = (u - stance) / (1.0 - stance)
    return Step((stance / 2 - u + s*s*(3.-2.*s)) * length, rise * sin(pi*s)**2, s, False)


class Rig:
    """A rest hierarchy and one complete model-space pose per evaluated frame."""

    def __init__(self, name, parent, layout):
        data = bpy.data.armatures.new(name)
        rig = bpy.data.objects.new(name, data)
        bpy.context.scene.collection.objects.link(rig)
        rig.parent = parent
        rig.show_in_front = True
        if bpy.context.mode != 'OBJECT':
            raise RuntimeError('Create rigs from object mode.')
        bpy.context.view_layer.objects.active = rig
        rig.select_set(True)
        bpy.ops.object.mode_set(mode='EDIT')
        try:
            for label, (up, frame, length) in layout.items():
                if length <= 0.0 or label in data.edit_bones:
                    raise ValueError('Invalid bone '+label)
                bone = data.edit_bones.new(label)
                if up:
                    bone.parent = data.edit_bones[up]
                bone.head = frame.translation
                bone.tail = frame @ Vector((0., 0., length))
                bone.align_roll(frame.to_3x3() @ Vector((0., -1., 0.)))
        finally:
            bpy.ops.object.mode_set(mode='OBJECT')
            rig.select_set(False)
        self.object = rig
        self.layout = layout
        self.rest = {b.name: b.matrix_local.copy() for b in data.bones}
        self.props = {}
        for key, (_, frame, _) in layout.items():
            target = frame @ _AXIS
            if not all(abs(a-b)<.00003 for x,y in zip(target,self.rest[key]) for a,b in zip(x,y)):
                raise ValueError('Rest transform mismatch on '+key)

    def anchor(self, joint):
        """Return a rigid socket at the bone head for accessories or a prop."""
        if joint not in self.props:
            ob = bpy.data.objects.new('Socket.' + joint, None)
            bpy.context.scene.collection.objects.link(ob)
            ob.parent = self.object
            ob.parent_type = 'BONE'
            ob.parent_bone = joint
            ob.empty_display_size = .007
            ob.matrix_basis = Matrix.Translation((0., -self.layout[joint][2], 0.)) @ _AXIS.inverted()
            self.props[joint] = ob
        return self.props[joint]

    def skin(self, ob, weights):
        """Install normalized influence groups on an identity mesh in armature coordinates."""
        if ob.parent is not None or ob.type != 'MESH' or ob.matrix_basis != Matrix.Identity(4):
            raise ValueError('Skin the unparented rest mesh at the origin.')
        groups = {}
        for v in ob.data.vertices:
            parts = weights(v.index, v.co)
            if not parts or any(k not in self.layout for k in parts):
                raise ValueError('Every vertex must be bound to known bones.')
            if any(w < 0 or not isfinite(w) for w in parts.values()) or abs(sum(parts.values()) - 1) > 1e-5:
                raise ValueError('Invalid weight on vertex '+str(v.index))
            for k,w in parts.items():
                if w > 0:
                    if k not in groups:
                        groups[k] = ob.vertex_groups.new(name=k)
                    groups[k].add([v.index], w, 'REPLACE')
        ob.parent = self.object
        mod = ob.modifiers.new('Studio skin', 'ARMATURE')
        mod.object = self.object
        mod.use_deform_preserve_volume = True
        return ob

    def pose(self, frames):
        if frames.keys() != self.layout.keys():
            raise ValueError('Missing or unknown pose channels.')
        matrices = {k: f @ _AXIS for k,f in frames.items()}
        for name,(parent,_,_) in self.layout.items():
            basis = self.rest[name]
            if parent:
                basis = matrices[parent] @ self.rest[parent].inverted() @ basis
            self.object.pose.bones[name].matrix_basis = basis.inverted() @ matrices[name]
