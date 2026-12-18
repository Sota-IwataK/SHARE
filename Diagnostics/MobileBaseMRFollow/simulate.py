"""Offline SE(2) reference for MR mobile-base rendering; no ROS/Unity dependencies."""
from __future__ import annotations
from dataclasses import dataclass
import argparse
import csv
import math
from pathlib import Path
import statistics
import unittest

DT = 0.05
N = 401
AUX = (0.45, 0.0)  # hypothetical marker relative to base, not measured AMIR geometry


def wrap(a):
    return math.atan2(math.sin(a), math.cos(a))


@dataclass(frozen=True)
class Pose:
    x: float
    y: float
    yaw: float

    def __matmul__(self, b):
        c, s = math.cos(self.yaw), math.sin(self.yaw)
        return Pose(self.x + c*b.x-s*b.y, self.y+s*b.x+c*b.y,
                    wrap(self.yaw+b.yaw))

    def inverse(self):
        c, s = math.cos(self.yaw), math.sin(self.yaw)
        return Pose(-c*self.x-s*self.y, s*self.x-c*self.y, wrap(-self.yaw))

    def marker(self):
        p = self @ Pose(*AUX, 0)
        return p.x, p.y


def calibration(anchor_base, odom_base):
    return anchor_base @ odom_base.inverse()


def errors(est, gt):
    return (math.hypot(est.x-gt.x, est.y-gt.y),
            abs(math.degrees(wrap(est.yaw-gt.yaw))),
            math.dist(est.marker(), gt.marker()))


def trajectory(name, t, sign):
    # Fixed synthetic trajectory, planar base pose; all speeds are assumed.
    if name == 'stationary':
        return Pose(0, 0, 0)
    if name == 'straight':
        return Pose(sign*.05*t, 0, 0)
    if name == 'lateral':
        return Pose(0, sign*.05*t, 0)
    if name == 'rotation':
        return Pose(0, 0, sign*.25*t)
    if name == 'mixed':
        # Circular arc + independent yaw (holonomic motion).
        return Pose(sign*.5*math.sin(.1*t),
                    .5*(1-math.cos(.1*t)), sign*.15*t)
    raise ValueError(name)


ROBOTS = {
    'A': (Pose(.8, -.4, .65), Pose(2.1, -.7, -.3), 1),
    'B': (Pose(-1.1, .9, -1.2), Pose(-.6, 1.3, .8), -1),
}
CASES = {
    # Scale, yaw drift rad/s (applied only while rotating/moving), network latency seconds.
    'ideal': (0.0, 0.0, 0.0),
    'drift': (.03, .005, 0.0),
    'delay': (0.0, 0.0, .2),
    'combined': (.03, .005, .2),
}
METHODS = ('fixed', 'odom', 'oracle_5s')
MOTIONS = ('stationary', 'straight', 'lateral', 'rotation', 'mixed')


def simulate(robot, motion, case):
    start, odom0, sign = ROBOTS[robot]
    scale, yaw_rate, delay = CASES[case]
    latency_steps = round(delay/DT)
    gt, odom = [], []
    for k in range(N):
        t = k*DT
        p = trajectory(motion, t, sign)
        bias = yaw_rate*t if motion != 'stationary' else 0.
        gt.append(start @ p)
        odom.append(odom0 @ Pose(p.x*(1+scale), p.y*(1+scale),
                                 wrap(p.yaw+sign*bias)))
    initial = calibration(gt[0], odom[0])
    correction = initial
    rows = []
    for k, truth in enumerate(gt):
        j = max(0, k-latency_steps)
        # Hypothetical exact external base observations every 5 s; delivered at
        # same latency as odom, paired by source timestamp. Not existing ROS Confirm.
        if j % round(5/DT) == 0:
            correction = calibration(gt[j], odom[j])
        estimates = {'fixed': gt[0], 'odom': initial @ odom[j],
                     'oracle_5s': correction @ odom[j]}
        for m, estimate in estimates.items():
            p, yaw, marker = errors(estimate, truth)
            rows.append(dict(robot=robot, motion=motion, case=case, method=m,
                             t_s=k*DT, source_t_s=j*DT, pos_m=p, yaw_deg=yaw,
                             marker_m=marker))
    return rows


def stats(vals):
    vals = sorted(vals)
    return (math.sqrt(statistics.fmean(x*x for x in vals)),
            vals[math.ceil(.95*len(vals))-1], vals[-1])


def summarize():
    result = []
    for motion in MOTIONS:
        for case in CASES:
            # Report each robot independently, never allow aggregate to hide cross-talk.
            for robot in ROBOTS:
                r = simulate(robot, motion, case)
                for method in METHODS:
                    subset = [x for x in r if x['method']==method]
                    row = dict(robot=robot, motion=motion, case=case, method=method,
                               samples=len(subset))
                    for field, unit in [('pos_m','m'),('yaw_deg','deg'),('marker_m','m')]:
                        for metric, value in zip(('rmse','p95','max'),stats([x[field] for x in subset])):
                            row[field.rsplit('_',1)[0]+'_'+metric+'_'+unit] = f'{value:.9f}'
                    result.append(row)
    return result


def save_csv(rows, path):
    # Exclusive create: never overwrite earlier evaluation evidence.
    with path.open('x', newline='', encoding='utf-8') as f:
        w = csv.DictWriter(f, fieldnames=list(rows[0]), lineterminator='\n')
        w.writeheader()
        w.writerows(rows)


class Tests(unittest.TestCase):
    def test_inverse_and_calibration(self):
        a, o = Pose(1.8,-2.0,1.2), Pose(-.3,3.1,-.8)
        self.assertLess(max(errors(calibration(a,o)@o,a)),1e-12)
        self.assertLess(max(errors(o@o.inverse(),Pose(0,0,0))),1e-12)

    def test_rotated_origin_and_lateral(self):
        p = Pose(1,2,math.pi/2) @ Pose(0,1,0)
        self.assertAlmostEqual(p.x,0)
        self.assertAlmostEqual(p.y,2)

    def test_ideal_tracks_both_robots_and_every_trajectory(self):
        for robot in ROBOTS:
            for motion in MOTIONS:
                rows = [r for r in simulate(robot,motion,'ideal') if r['method']=='odom']
                self.assertLess(max(max(r['pos_m'],r['yaw_deg'],r['marker_m']) for r in rows),1e-10)

    def test_yaw_wrap(self):
        e = errors(Pose(0,0,math.radians(179)),Pose(0,0,math.radians(-179)))
        self.assertAlmostEqual(e[1],2)

    def test_delay_bound_straight_rotation(self):
        for robot in ROBOTS:
            for motion, key, expected in [('straight','pos_m',.01),
                                          ('lateral','pos_m',.01),
                                          ('rotation','yaw_deg',math.degrees(.05))]:
                rows = [r for r in simulate(robot,motion,'delay') if r['method']=='odom']
                self.assertAlmostEqual(max(r[key] for r in rows),expected)

    def test_stationary_no_motion(self):
        for robot in ROBOTS:
            for case in CASES:
                self.assertLess(max(r['marker_m'] for r in simulate(robot,'stationary',case)),1e-10)

    def test_cross_robot_wrong_calibration_detected(self):
        a, ao, _ = ROBOTS['A']
        b, bo, _ = ROBOTS['B']
        self.assertGreater(errors(calibration(a,ao)@bo,b)[0],.1)

    def test_oracle_correction_not_guaranteed_under_delay(self):
        rows = simulate('A','rotation','combined')
        # Upper bound on theoretical ideal repeated localization with configured delay.
        self.assertGreater(max(r['yaw_deg'] for r in rows if r['method']=='oracle_5s'),0.)

    def test_fixed_baseline_not_moving(self):
        rows = [r for r in simulate('A','straight','ideal') if r['method']=='fixed']
        self.assertAlmostEqual(rows[-1]['pos_m'],1.)

    def test_summary_shape(self):
        self.assertEqual(len(summarize()),len(MOTIONS)*len(CASES)*len(ROBOTS)*len(METHODS))


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--test', action='store_true')
    p.add_argument('--summary', type=Path)
    p.add_argument('--trace', type=Path, help='optional per-sample output')
    args = p.parse_args()
    if args.test:
        result = unittest.TextTestRunner(verbosity=2).run(unittest.defaultTestLoader.loadTestsFromTestCase(Tests))
        if not result.wasSuccessful():
            raise SystemExit(1)
    if args.summary:
        save_csv(summarize(),args.summary)
    if args.trace:
        save_csv([row for motion in MOTIONS for case in CASES for robot in ROBOTS
                  for row in simulate(robot,motion,case)],args.trace)


if __name__ == '__main__':
    main()
