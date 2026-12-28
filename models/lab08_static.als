module route_structure

abstract sig User {}
sig Dispatcher, Driver extends User {}
sig Vehicle {}
sig RouteStop {}

abstract sig RouteStatus {}
one sig DRAFT, ASSIGNED, IN_PROGRESS, SUSPENDED, COMPLETED extends RouteStatus {}

abstract sig ExecutionPhase {}
one sig LOADING, IN_TRANSIT, AT_STOP, RETURNING extends ExecutionPhase {}

sig RoutingPlan {
  creator: one Dispatcher,
  routes: set Route
}

sig Route {
  stops: some RouteStop,
  driver: lone Driver,
  vehicle: lone Vehicle,
  status: one RouteStatus,
  executionPhase: lone ExecutionPhase
}

fact OnePlanPerRoute {
  all r: Route | one p: RoutingPlan | r in p.routes
}

fact OneRoutePerStop {
  all s: RouteStop | one r: Route | s in r.stops
}

fact ConfirmedAssignment {
  all r: Route {
    (some r.driver) iff r.status != DRAFT
    (some r.vehicle) iff r.status != DRAFT
  }
}

fact PhaseByStatus {
  all r: Route {
    (some r.executionPhase) iff r.status in IN_PROGRESS + SUSPENDED + COMPLETED
    r.status = SUSPENDED implies r.executionPhase in IN_TRANSIT + RETURNING
    r.status = COMPLETED implies r.executionPhase = RETURNING
  }
}

pred DraftAndAssigned {
  some p: RoutingPlan |
    DRAFT in p.routes.status and ASSIGNED in p.routes.status
}
run DraftAndAssigned for 3 but 5 RouteStatus, 4 ExecutionPhase expect 1

pred SuspendedTrip {
  some r: Route | r.status = SUSPENDED and #r.stops >= 2
}
run SuspendedTrip for 3 but 5 RouteStatus, 4 ExecutionPhase expect 1

assert DistinctRoutesHaveSeparateStops {
  all disj a, b: Route | no (a.stops & b.stops)
}
check DistinctRoutesHaveSeparateStops for 5 expect 0

assert PhasedRouteHasCrew {
  all r: Route | some r.executionPhase implies (one r.driver and one r.vehicle)
}
check PhasedRouteHasCrew for 5 expect 0

assert NoPhaseMeansDraft {
  all r: Route | no r.executionPhase implies r.status = DRAFT
}
check NoPhaseMeansDraft for 1 but 2 User, 5 RouteStatus, 4 ExecutionPhase expect 1

assert NoPhaseMeansDraftOrAssigned {
  all r: Route | no r.executionPhase implies r.status in DRAFT + ASSIGNED
}
check NoPhaseMeansDraftOrAssigned for 5 expect 0
