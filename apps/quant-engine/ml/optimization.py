"""ML02: constrained classical optimization, decimal annual moments.
All solutions are full-sample research, not investment recommendations.
"""
from dataclasses import dataclass
import numpy as np
from scipy.optimize import minimize, linprog

@dataclass
class Allocation:
    weights: np.ndarray
    mean: float
    volatility: float
    sharpe: float | None
    certificate_gap: float
    active_lower: list
    active_upper: list
    objective: str

class PortfolioProblem:
    """Long-only, fully invested, uniform cap, optional return floor.
    QP certificates use a linear minimization oracle: for convex f,
    f(w)-f(w*) <= grad f(w) @ (w - argmin feasible grad f(w) @ v).
    The recorded gap is in scaled objective units.
    """
    def __init__(self, mu, cov, cap=.40, rf=.03):
        self.mu=np.asarray(mu,float)
        self.cov=np.asarray(cov,float)
        self.cap=float(cap); self.rf=float(rf)
        self.n=len(self.mu) if self.mu.ndim==1 else 0
        if self.n<2 or self.cov.shape!=(self.n,self.n):
            raise ValueError('Incompatible moments.')
        if not np.isfinite(self.mu).all() or not np.isfinite(self.cov).all() or not np.isfinite([self.cap,self.rf]).all():
            raise ValueError('Nonfinite inputs.')
        if not 0<self.cap<=1 or self.cap*self.n<1-1e-12:
            raise ValueError('Infeasible weight cap.')
        if not np.allclose(self.cov,self.cov.T,rtol=0,atol=1e-10):
            raise ValueError('Covariance must be symmetric.')
        self.cov=(self.cov+self.cov.T)/2
        if np.linalg.eigvalsh(self.cov).min() < -1e-10:
            raise ValueError('Covariance must be positive semidefinite.')
        self.scale=max(float(np.max(np.abs(self.cov))),1e-10)
        self.mscale=max(float(np.ptp(self.mu)),1e-6)
        self.bounds=[(0,self.cap)]*self.n
        self.eq={'type':'eq','fun':lambda w:w.sum()-1,'jac':lambda w:np.ones(self.n)}
        self.max_w=self._linear(-self.mu)
        self.max_mean=float(self.mu@self.max_w)

    def _linear(self, c, target=None):
        kw={}
        if target is not None:
            kw={'A_ub':[-self.mu/self.mscale],'b_ub':[-target/self.mscale]}
        res=linprog(c,A_eq=[np.ones(self.n)],b_eq=[1.],bounds=self.bounds,method='highs',**kw)
        if not res.success:
            raise ValueError(f'Linear feasibility/optimality check failed: {res.message}')
        return res.x

    def _validate(self,w,target=None):
        w=np.asarray(w,float)
        if not np.isfinite(w).all() or abs(w.sum()-1)>2e-8 or w.min() < -2e-8 or w.max()>self.cap+2e-8:
            raise RuntimeError('Solver returned infeasible weights.')
        if target is not None and self.mu@w < target-2e-8:
            raise RuntimeError('Solver missed target return.')
        # Round-off only; no silent repair of genuine infeasibility.
        w=np.clip(w,0,self.cap)
        if abs(w.sum()-1)>2e-8: raise RuntimeError('Weight sum after clipping.')
        return w

    def _result(self,w,objective,gap,target=None):
        w=self._validate(w,target)
        mean=float(self.mu@w)
        var=float(w@self.cov@w)
        if var < -1e-10: raise RuntimeError('Negative variance.')
        vol=float(np.sqrt(max(0,var)))
        return Allocation(w,mean,vol,(mean-self.rf)/vol if vol>1e-10 else None,
                          float(gap),np.flatnonzero(w<1e-7).tolist(),
                          np.flatnonzero(w>self.cap-1e-7).tolist(),objective)

    def _qp(self, h, c, objective, target=None):
        if target is not None:
            target=float(target)
            if not np.isfinite(target) or target>self.max_mean+1e-10:
                raise ValueError('Target exceeds feasible maximum return.')
        scale=max(float(np.max(np.abs(h))),float(np.max(np.abs(c))),1e-10)
        h,c=h/scale,c/scale
        f=lambda w:float(.5*w@h@w+c@w)
        grad=lambda w:h@w+c
        cons=[self.eq]
        x0=np.full(self.n,1/self.n)
        if target is not None:
            cons.append({'type':'ineq','fun':lambda w:float((self.mu@w-target)/self.mscale),
                         'jac':lambda w:self.mu/self.mscale})
            if self.mu@x0<target: x0=self.max_w.copy()
        # Fixed feasible set when cap == 1/n; avoid redundant constraint singularity.
        if abs(self.cap*self.n-1)<1e-12:
            w=x0
        else:
            res=minimize(f,x0,jac=grad,method='SLSQP',bounds=self.bounds,constraints=cons,
                         options={'ftol':1e-13,'maxiter':1500})
            if not res.success:
                raise RuntimeError(f'{objective}: {res.message}')
            w=res.x
        w=self._validate(w,target)
        g=grad(w)
        gap=max(0.,float(g@(w-self._linear(g,target))))
        if gap>2e-6:
            raise RuntimeError(f'{objective}: convex certificate gap too large ({gap:g}).')
        return self._result(w,objective,gap,target)

    def equal_weight(self):
        return self._result(np.full(self.n,1/self.n),'equal_weight',0.)

    def minimum_variance(self):
        return self._qp(2*self.cov,np.zeros(self.n),'minimum_variance')

    def maximum_return(self):
        # Ties resolved by minimum variance among maximum-return allocations.
        return self._qp(2*self.cov,np.zeros(self.n),'maximum_return',self.max_mean)

    def target_return(self,target):
        return self._qp(2*self.cov,np.zeros(self.n),'target_return',target)

    def mean_variance(self,risk_aversion):
        lam=float(risk_aversion)
        if not np.isfinite(lam) or lam<0:
            raise ValueError('Risk aversion must be nonnegative and finite.')
        if lam==0: return self.maximum_return()
        return self._qp(lam*self.cov,-self.mu,'mean_variance')

    def maximum_sharpe(self):
        """Positive-excess tangency problem via convex fractional transform.
        a=(mu-rf)/max attainable excess; y=w/(a'w).
        Minimize y'Cov y subject to a'y=1, y>=0, y<=cap*sum(y).
        Recover w=y/sum(y). If no positive excess feasible, explicitly decline.
        """
        excess=self.max_mean-self.rf
        if excess<=1e-10:
            raise ValueError('No feasible positive excess return; positive-excess tangency unavailable.')
        a=(self.mu-self.rf)/excess
        C=self.cov/self.scale
        B=self.cap*np.ones((self.n,self.n))-np.eye(self.n)
        f=lambda y:float(y@C@y)
        jac=lambda y:2*C@y
        if abs(self.cap*self.n-1)<1e-12:
            w=np.full(self.n,1/self.n)
        else:
            res=minimize(f,self.max_w,jac=jac,method='SLSQP',bounds=[(0,None)]*self.n,
                         constraints=[{'type':'eq','fun':lambda y:a@y-1,'jac':lambda y:a},
                                      {'type':'ineq','fun':lambda y:B@y,'jac':lambda y:B}],
                         options={'ftol':1e-13,'maxiter':2000})
            if not res.success: raise RuntimeError(f'maximum_sharpe: {res.message}')
            y=res.x
            if abs(a@y-1)>2e-8 or (B@y).min() < -2e-8 or y.min() < -2e-8 or y.sum()<=0:
                raise RuntimeError('Tangency transform infeasible.')
            w=y/y.sum()
        w=self._validate(w)
        vol=float(np.sqrt(max(0,w@self.cov@w)))
        if vol<=1e-10: raise ValueError('Positive excess with zero risk; finite Sharpe optimum undefined.')
        s=float((self.mu@w-self.rf)/vol)
        if s<=0: raise RuntimeError('Tangency solution has nonpositive excess.')
        # Concave supporting-hyperplane certificate for excess - S*vol.
        # Its optimal value is zero at a globally optimal positive Sharpe.
        g=self.mu-self.rf-s*(self.cov@w)/vol
        g=g/max(float(np.max(np.abs(self.mu-self.rf))),1e-10)
        gap=max(0.,float(g@(self._linear(-g)-w)))
        if gap>2e-6: raise RuntimeError(f'Tangency certificate gap too large ({gap:g}).')
        return self._result(w,'maximum_sharpe',gap)

    def frontier(self,points=41):
        if not isinstance(points,int) or not 2<=points<=201:
            raise ValueError('Frontier points must be an integer in [2,201].')
        low=self.minimum_variance()
        if self.max_mean-low.mean<=1e-10: return [(low.mean,low)]
        out=[(low.mean,low)]
        for target in np.linspace(low.mean,self.max_mean,points)[1:]:
            out.append((float(target),self.target_return(target)))
        return out
