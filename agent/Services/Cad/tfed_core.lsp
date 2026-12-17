;;; Trimble Federation Gabotoxic - rutinas para AutoCAD Core Console (accoreconsole.exe)
;;; Las llama el Agente Local. No requiere ActiveX (vla-*), que no existe en Core Console.

(defun tfed:open (path mode) (if path (open path mode)))

(defun tfed:log (path msg / f)
  ;; Abre y cierra en cada línea para que el Agente pueda leer el avance en vivo.
  (if (setq f (tfed:open path "a"))
    (progn (write-line msg f) (close f))
  )
)

(defun tfed:prepare (dxf report / ss)
  (setvar "CMDECHO" 0)
  (setvar "FILEDIA" 0)
  (setvar "OSMODE" 0)
  (command "_.UNDO" "_Control" "_None")
  ;; Si Core Console no abrió el DXF con /i, se importa aquí.
  (setq ss (ssget "_X"))
  (if (and (null ss) dxf)
    (progn
      (tfed:log report "Importando DXF con DXFIN...")
      (command "_.DXFIN" dxf)
    )
  )
  (tfed:log report "DXF_OK")
)

(defun tfed:rename-layers (pairs / p e d)
  (foreach p pairs
    (if (and (setq e (tblobjname "LAYER" (car p)))
             (not (tblsearch "LAYER" (cdr p)))
             (/= (strcase (car p)) (strcase (cdr p))))
      (progn
        (setq d (entget e))
        (entmod (subst (cons 2 (cdr p)) (assoc 2 d) d))
      )
    )
  )
)

(defun tfed:etype (e / d)
  (if (and e (setq d (entget e))) (cdr (assoc 0 d)))
)

(defun tfed:save (out report)
  (command "_.ZOOM" "_E")
  (command "_.SAVEAS" "2018" out)
  (tfed:log report "SAVED")
)

;;; Polyfaces -> MESH -> 3D SOLID. Lo que no cierre como sólido se borra (no quedan mallas).
(defun tfed:run3d (dxf out report base insunits pairs / ss n i e before m s ok fail)
  (tfed:prepare dxf report)
  (setvar "INSUNITS" insunits)
  (setvar "DELOBJ" 1)
  (setvar "SMOOTHMESHCONVERT" 2) ; facetado, caras coplanares unidas
  (setq ss (ssget "_X" '((0 . "POLYLINE") (-4 . "&") (70 . 64))))
  (setq n (if ss (sslength ss) 0) i 0 ok 0 fail 0)
  (tfed:log report (strcat "TOTAL " (itoa n)))
  (while (< i n)
    (setq e (ssname ss i))
    (setq before (entlast))
    (command "_.MESHSMOOTH" e "")
    (setq m (entlast))
    (if (and m (not (eq m before)) (= (tfed:etype m) "MESH"))
      (progn
        (setq before (entlast))
        (command "_.CONVTOSOLID" m "")
        (setq s (entlast))
        (if (and s (not (eq s before)) (= (tfed:etype s) "3DSOLID"))
          (setq ok (1+ ok))
          (progn
            (setq fail (1+ fail))
            (if (tfed:etype m) (entdel m))
          )
        )
      )
      (progn
        (setq fail (1+ fail))
        (if (tfed:etype e) (entdel e))
      )
    )
    (setq i (1+ i))
    (if (= 0 (rem i 250))
      (tfed:log report (strcat "PROGRESS " (itoa i) "/" (itoa n) " OK " (itoa ok) " FAIL " (itoa fail)))
    )
  )
  ;; Limpieza final: no debe quedar ninguna malla ni polyface
  (if (setq ss (ssget "_X" '((-4 . "<OR") (0 . "MESH") (0 . "POLYLINE") (0 . "3DFACE") (0 . "POLYFACE") (-4 . "OR>"))))
    (command "_.ERASE" ss "")
  )
  (tfed:rename-layers pairs)
  (if (and base (setq ss (ssget "_X")))
    (command "_.MOVE" ss "" "0,0,0" base)
  )
  (tfed:log report (strcat "SOLIDS " (itoa ok)))
  (tfed:log report (strcat "FAILED " (itoa fail)))
  (tfed:save out report)
  (tfed:log report "DONE")
)

;;; DXF 2D (flatshot / planta) -> DWG
(defun tfed:run2d (dxf out report insunits ltscale pairs)
  (tfed:prepare dxf report)
  (setvar "INSUNITS" insunits)
  (if (> ltscale 0) (setvar "LTSCALE" ltscale))
  (tfed:rename-layers pairs)
  (tfed:save out report)
  (tfed:log report "DONE")
)

(princ)
