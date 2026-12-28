module route_lifecycle

abstract sig RouteStatus {}
one sig DRAFT, ASSIGNED, IN_PROGRESS, SUSPENDED, COMPLETED extends RouteStatus {}

abstract sig ExecutionPhase {}
one sig LOADING, IN_TRANSIT, AT_STOP, RETURNING extends ExecutionPhase {}

abstract sig VehicleStatus {}
one sig ACTIVE, IN_REPAIR, DECOMMISSIONED extends VehicleStatus {}

sig ServiceDate {}
sig Driver { workDays: set ServiceDate }
sig Vehicle { condition: one VehicleStatus }
sig RouteStop {}
sig StopList { entries: seq RouteStop }

fact StopLists {
  all l: StopList {
    some l.entries
    all s: RouteStop | lone (l.entries).s
  }
}

sig Route {
  var status: lone RouteStatus,
  var day: lone ServiceDate,
  var itinerary: lone StopList,
  var driver: lone Driver,
  var vehicle: lone Vehicle,
  var phase: lone ExecutionPhase,
  var handled: set RouteStop
}

fun stopsOf[l: lone StopList]: set RouteStop { Int.(l.entries) }

fact InitialState {
  no status
  no day
  no itinerary
  no driver
  no vehicle
  no phase
  no handled
}

pred routeInvariant {
  all r: Route {
    (some r.day) iff (some r.status)
    (some r.itinerary) iff (some r.status)
    (some r.driver) iff (some r.status and r.status != DRAFT)
    (some r.vehicle) iff (some r.status and r.status != DRAFT)
    (some r.phase) iff (some r.status and r.status in IN_PROGRESS + SUSPENDED + COMPLETED)
    r.status = SUSPENDED implies r.phase in IN_TRANSIT + RETURNING
    r.status = COMPLETED implies r.phase = RETURNING
    r.handled in stopsOf[r.itinerary]
  }
  all disj a, b: Route | no (stopsOf[a.itinerary] & stopsOf[b.itinerary])
}

pred keepOthers[r: Route] {
  all q: Route - r {
    q.status' = q.status
    q.day' = q.day
    q.itinerary' = q.itinerary
    q.driver' = q.driver
    q.vehicle' = q.vehicle
    q.phase' = q.phase
    q.handled' = q.handled
  }
}

pred keepAssignment[r: Route] {
  r.driver' = r.driver
  r.vehicle' = r.vehicle
}

pred keepPlan[r: Route] {
  r.day' = r.day
  r.itinerary' = r.itinerary
}

pred listAvailable[r: Route, l: StopList] {
  all q: Route - r | no (stopsOf[l] & stopsOf[q.itinerary])
}

pred acceptDraft[r: Route, date: ServiceDate, l: StopList] {
  no r.status
  listAvailable[r, l]

  r.status' = DRAFT
  r.day' = date
  r.itinerary' = l
  no r.driver'
  no r.vehicle'
  no r.phase'
  no r.handled'
  keepOthers[r]
}

pred oneEdit[oldList, newList: StopList] {
  let a = stopsOf[oldList], b = stopsOf[newList] |
    (a = b and oldList.entries != newList.entries)
    or (
      ((a in b and one (b - a)) or (b in a and one (a - b)))
      and (all x, y: a & b |
        (sum[(oldList.entries).x] < sum[(oldList.entries).y]) iff
        (sum[(newList.entries).x] < sum[(newList.entries).y]))
    )
}

pred editStops[r: Route, l: StopList] {
  r.status = DRAFT
  listAvailable[r, l]
  oneEdit[r.itinerary, l]

  r.itinerary' = l
  r.status' = r.status
  r.day' = r.day
  r.phase' = r.phase
  r.handled' = r.handled
  keepAssignment[r]
  keepOthers[r]
}

pred discard[r: Route] {
  r.status = DRAFT

  no r.status'
  no r.day'
  no r.itinerary'
  no r.driver'
  no r.vehicle'
  no r.phase'
  no r.handled'
  keepOthers[r]
}

pred removeLastStop[r: Route] {
  one stopsOf[r.itinerary]
  discard[r]
}

pred assign[r: Route, d: Driver, v: Vehicle] {
  r.status = DRAFT
  r.day in d.workDays
  v.condition = ACTIVE

  r.status' = ASSIGNED
  r.driver' = d
  r.vehicle' = v
  r.phase' = r.phase
  r.handled' = r.handled
  keepPlan[r]
  keepOthers[r]
}

pred unassign[r: Route] {
  r.status = ASSIGNED

  r.status' = DRAFT
  no r.driver'
  no r.vehicle'
  r.phase' = r.phase
  r.handled' = r.handled
  keepPlan[r]
  keepOthers[r]
}

pred updateTrip[r: Route, st: RouteStatus, ph: ExecutionPhase, done: set RouteStop] {
  r.status' = st
  r.phase' = ph
  r.handled' = done
  keepPlan[r]
  keepAssignment[r]
  keepOthers[r]
}

pred start[r: Route] {
  r.status = ASSIGNED
  updateTrip[r, IN_PROGRESS, LOADING, r.handled]
}

pred departDepot[r: Route] {
  r.status = IN_PROGRESS
  r.phase = LOADING
  updateTrip[r, IN_PROGRESS, IN_TRANSIT, r.handled]
}

pred arriveAtStop[r: Route] {
  r.status = IN_PROGRESS
  r.phase = IN_TRANSIT
  updateTrip[r, IN_PROGRESS, AT_STOP, r.handled]
}

pred recordStopResult[r: Route] {
  r.status = IN_PROGRESS
  r.phase = AT_STOP
  let current = (r.itinerary.entries)[#(r.handled)] | {
    one current
    current not in r.handled
    let done = r.handled + current |
      updateTrip[r, IN_PROGRESS,
        (done = stopsOf[r.itinerary] implies RETURNING else IN_TRANSIT), done]
  }
}

pred suspend[r: Route] {
  r.status = IN_PROGRESS
  r.phase in IN_TRANSIT + RETURNING
  updateTrip[r, SUSPENDED, r.phase, r.handled]
}

pred resume[r: Route] {
  r.status = SUSPENDED
  updateTrip[r, IN_PROGRESS, r.phase, r.handled]
}

pred complete[r: Route] {
  r.status = IN_PROGRESS
  r.phase = RETURNING
  updateTrip[r, COMPLETED, RETURNING, r.handled]
}

pred stutter {
  status' = status
  day' = day
  itinerary' = itinerary
  driver' = driver
  vehicle' = vehicle
  phase' = phase
  handled' = handled
}

pred step {
  stutter
  or (some r: Route, date: ServiceDate, l: StopList | acceptDraft[r, date, l])
  or (some r: Route, l: StopList | editStops[r, l])
  or (some r: Route, d: Driver, v: Vehicle | assign[r, d, v])
  or (some r: Route |
    removeLastStop[r] or discard[r] or unassign[r] or start[r]
    or departDepot[r] or arriveAtStop[r] or recordStopResult[r]
    or suspend[r] or resume[r] or complete[r])
}

fact Transitions { always step }

assert InvariantPreserved { always routeInvariant }
check InvariantPreserved for 2 but 5 RouteStatus, 4 ExecutionPhase, 3 VehicleStatus, 8 steps expect 0

pred atPhase[r: Route, p: ExecutionPhase] {
  r.status = IN_PROGRESS and r.phase = p
}

pred VisitEveryState {
  some r: Route | {
    all s: RouteStatus | eventually (r.status = s)
    all p: ExecutionPhase | eventually atPhase[r, p]
  }
}
run VisitEveryState for 1 but 5 RouteStatus, 4 ExecutionPhase, 3 VehicleStatus, 12 steps expect 1

pred DiscardDraft {
  some r: Route | eventually (discard[r] and after (no r.status))
}
run DiscardDraft for 1 but 5 RouteStatus, 4 ExecutionPhase, 3 VehicleStatus, 4 steps expect 1

pred FullTrip {
  some r: Route, t: ServiceDate, l: StopList, d: Driver, v: Vehicle | {
    #stopsOf[l] = 2
    acceptDraft[r, t, l] ; assign[r, d, v] ; start[r] ;
    departDepot[r] ; arriveAtStop[r] ; recordStopResult[r] ;
    arriveAtStop[r] ; recordStopResult[r] ; complete[r] ;
    (r.status = COMPLETED and r.handled = stopsOf[l])
  }
}
run FullTrip for 1 but 2 RouteStop, 2 seq, 5 RouteStatus, 4 ExecutionPhase, 3 VehicleStatus, 10 steps expect 1

pred tripsFinish {
  all r: Route | always (r.status = IN_PROGRESS implies eventually (r.status = COMPLETED))
}
assert StartedTripsFinish { tripsFinish }
check StartedTripsFinish for 1 but 2 RouteStop, 2 seq, 5 RouteStatus, 4 ExecutionPhase, 3 VehicleStatus, 12 steps expect 1

pred fairService {
  all r: Route | {
    always (atPhase[r, LOADING] implies eventually departDepot[r])
    always (atPhase[r, AT_STOP] implies eventually recordStopResult[r])
    always (r.status = SUSPENDED implies eventually resume[r])
    (eventually always atPhase[r, IN_TRANSIT]) implies (always eventually arriveAtStop[r])
    (eventually always atPhase[r, RETURNING]) implies (always eventually complete[r])
  }
}
assert FinishWithFairService { fairService implies tripsFinish }
check FinishWithFairService for 1 but 2 RouteStop, 2 seq, 5 RouteStatus, 4 ExecutionPhase, 3 VehicleStatus, 12 steps expect 1

pred fairTravel {
  all r: Route | {
    (always eventually atPhase[r, IN_TRANSIT]) implies (always eventually arriveAtStop[r])
    (always eventually atPhase[r, RETURNING]) implies (always eventually complete[r])
  }
}
assert FinishWithFairTravel { (fairService and fairTravel) implies tripsFinish }
check FinishWithFairTravel for 1 but 2 RouteStop, 2 seq, 5 RouteStatus, 4 ExecutionPhase, 3 VehicleStatus, 12 steps expect 0

pred FairFullTrip { fairService and fairTravel and FullTrip }
run FairFullTrip for 1 but 2 RouteStop, 2 seq, 5 RouteStatus, 4 ExecutionPhase, 3 VehicleStatus, 10 steps expect 1
