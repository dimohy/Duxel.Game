"""A small digitigrade character. Units are metres, forward -Y. The paws, back and tail
are driven by separate targets on a real Blender armature. Sample any frame independently.
"""
from math import cos, sin, pi, tau, sqrt
from mathutils import Vector as V, Quaternion as Q, Euler
from film_rig import Rig, transform, stride, two_bone


def bone(p, q):
    # Align without the singularity of tracking positive Z towards a descending leg.
    return transform(p, V((0, 0, -1)).rotation_difference(q - p) @ Q((1, 0, 0), pi))


def tail_link(p, q):
    return transform(p, V((0, 0, 1)).rotation_difference(q - p))


class Quadruped:
    stride_length = .418
    stance = .627
    paw_height = .023
    tail_links = 8
    link_length = .049

    def __init__(self, parent, name='Paws'):
        self.parent = parent
        self.rest = {}
        self.legs = {}
        self.contacts = {}
        self.joints = {}
        self.spine = V((0, .116, .251))
        self.breast = V((0, -.118, .239))
        self.neck = V((0, -.162, .284))
        self.head = V((0, -.209, .319))
        self.hips = V((0, .114, .246))
        self.tail = V((0, .195, .264))
        layout = self.rest
        layout['Pelvis'] = (None, transform(self.spine), .052)
        layout['Chest'] = ('Pelvis', transform(self.breast), .061)
        layout['Neck'] = ('Chest', transform(self.neck), .024)
        layout['Head'] = ('Neck', transform(self.head), .046)
        for front in (True, False):
            for side in (-1, 1):
                names = ('UpperFore', 'LowerFore', 'Wrist', 'Paw') if front else ('Thigh', 'Shank', 'Hock', 'Pad')
                names = tuple(s + ('.L' if side > 0 else '.R') for s in names)
                # Hind foot precedes the fore foot on the same side (lateral sequence).
                phase = (.5 if side < 0 else 0.) + (.246 if front else 0.)
                points = self.limb(front, side, self.breast if front else self.hips, 0., 0., 0.)
                self.legs[(front, side)] = names, points, phase
                up = 'Chest' if front else 'Pelvis'
                for label, a, b in zip(names, points, points[1:]):
                    layout[label] = (up, bone(a, b), (b - a).length)
                    up = label
                layout[names[-1]] = (up, transform(points[-1]), .028)
        self.tail_points = self.tail_path(self.tail, 0., 0.)
        up = 'Pelvis'
        for j, (a,b) in enumerate(zip(self.tail_points, self.tail_points[1:])):
            label = f'Tail.{j:02}'
            layout[label] = (up, tail_link(a,b), self.link_length)
            up = label
        self.rig = Rig(name, parent, layout)

    def limb(self, front, side, start, offset, height, phase):
        shoulder = start + V((side * (.048 if front else .053), 0, 0))
        x = side * (.045 if front else .049)
        contact = V((x, (-.139 if front else .116) - offset, self.paw_height + height))
        if front:
            dy = .012 - offset * .066 + .012 * sin(phase * pi)
            end = contact + V((0., dy, sqrt(.038**2 - dy**2)))
            lengths = .116, .119
            pole = (.1 * side, 1., .08)
        else:
            dy = .048 + .054 * (.5 - .5 * cos(phase * tau)) * .35
            end = contact + V((.004 * side, dy, sqrt(.093**2 - dy**2 - .004**2)))
            lengths = .126, .129
            pole = (.1 * side, -1., 0.)
        knee, solved = two_bone(shoulder, end, pole, *lengths)
        if (solved - end).length > .00001:
            raise ValueError(f'Leg out of reach: {front} {side} {(solved-end).length}')
        return shoulder, knee, end, contact

    def tail_path(self, base, frame, progress):
        path = [base.copy()]
        for j in range(self.tail_links):
            u = j / (self.tail_links - 1)
            # Delayed muscular wave over a high question-mark curve. The root never swings the body.
            pitch = .53 + .77 * sin(u * pi * .77) + .21*u + .99*u**4
            pitch += .12 * sin(frame * .073 - u*2.7) + .093 * sin(progress * tau - u)
            lateral = .16 * sin(frame * .065 - u*2.37) + .07 * sin(progress * tau + .38 - u*3)
            direction = V((lateral, cos(pitch), sin(pitch))).normalized()
            path.append(path[-1] + direction * self.link_length)
        return path

    def pose(self, frame, *, cycles=None, base=None, look=(0., 0., 0.), head_lift=0.):
        active = 0. if cycles is None else 1.
        cycle = 0. if cycles is None else cycles
        if base is not None:
            self.parent.location = V(base) + self.parent.rotation_euler.to_matrix() @ V(
                (0, -cycle * self.stride_length * self.parent.scale.y, 0))
        phase = cycle * tau
        back = V((.008 * sin(phase - .21) * active, 0., .008 * sin(2*phase - 1.82) * active))
        front = V((.007 * sin(phase - 1.79) * active, 0., -.005 * sin(2*phase - 1.72) * active))
        breath = .0017 * sin(frame * .148)
        front.z += breath
        head = self.head + front * .38 + V((0., .005 * sin(phase) * active, head_lift + breath))
        neck = self.neck + front * .79 + V((0., .002 * sin(phase) * active, head_lift * .51))
        f = {'Pelvis': transform(self.spine + back, (0., 0., .038 * active * cos(phase))),
             'Chest': transform(self.breast + front, (0., 0., -.055 * active * cos(phase))),
             'Neck': transform(neck, Euler(look).to_quaternion().slerp(Q(), .41)),
             'Head': transform(head, look)}
        self.contacts.clear()
        for (is_front, side), (names, _, delay) in self.legs.items():
            step = stride(cycle, delay, self.stride_length, .058 if is_front else .051, self.stance)
            origin = self.breast + front if is_front else self.hips + back
            points = self.limb(is_front, side, origin, step.offset * active, step.height * active, step.swing * active)
            for label, a,b in zip(names, points, points[1:]):
                f[label] = bone(a, b)
            roll = .22 * sin(tau * step.swing) * sin(pi * step.swing) * active
            f[names[-1]] = transform(points[-1], (roll, 0., side * .045))
            self.contacts[names[-1]] = (points[-1], step.planted or not active)
        path = self.tail_path(self.tail + back, frame, cycle)
        for j, (a, b) in enumerate(zip(path, path[1:])):
            f[f'Tail.{j:02}'] = tail_link(a,b)
        self.rig.pose(f)
        self.joints = f
        return f
